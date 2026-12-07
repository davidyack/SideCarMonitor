using SideCarTasks.Retirement;

namespace SideCarTasks.Tests;

/// <summary>Account owners (you / spouse / joint): normalization, owner-based RMDs, and the step-up at a death.</summary>
public class RetirementOwnerTests
{
    private static ReturnPath Flat(int years)
    {
        var p = new ReturnPath(years);
        for (var t = 0; t < years; t++) { for (var k = 0; k < 4; k++) p.R[t * 4 + k] = 0; p.Inflation[t] = 0; }
        return p;
    }

    private static RetirementProfile Retirees()
    {
        var p = new RetirementProfile
        {
            Filing = "married", EssentialSpending = 30000, DiscretionarySpending = 0, DiscretionaryDeclineAfter75 = 0,
            Primary = new PersonProfile { Name = "Ann", BirthDate = new DateOnly(1950, 3, 1), RetireAge = 60, LifeExpectancy = 95, NoSocialSecurity = true },
            Spouse = new PersonProfile { Name = "Bo", BirthDate = new DateOnly(1966, 3, 1), RetireAge = 55, LifeExpectancy = 95, NoSocialSecurity = true },
            Healthcare = new HealthcareProfile { Pre65PerPerson = 0, MedicareExtrasPerPerson = 0 },
            Strategy = new StrategyProfile { BucketYears = 0, RothConversion = "none" },
        };
        p.Normalize();
        return p;
    }

    [Fact]
    public void Normalize_JointOnlyForTaxableWhenMarried()
    {
        Assert.Equal(AccountOwners.Primary, AccountOwners.Normalize(2, TaxTypes.PreTax, married: true));
        Assert.Equal(AccountOwners.Primary, AccountOwners.Normalize(2, TaxTypes.Roth, married: true));
        Assert.Equal(AccountOwners.Primary, AccountOwners.Normalize(2, TaxTypes.Hsa, married: true));
        Assert.Equal(AccountOwners.Joint, AccountOwners.Normalize(2, TaxTypes.Taxable, married: true));
        Assert.Equal(AccountOwners.Joint, AccountOwners.Normalize(2, TaxTypes.Cash, married: true));
        Assert.Equal(AccountOwners.Primary, AccountOwners.Normalize(1, TaxTypes.Taxable, married: false));
        Assert.Equal(AccountOwners.Joint, AccountOwners.Default(TaxTypes.Taxable, true));
        Assert.Equal(AccountOwners.Primary, AccountOwners.Default(TaxTypes.PreTax, true));

        // Older profiles (version 1): a married couple's brokerage filed under the primary becomes joint; IRAs don't.
        var old = RetirementFixtures.Couple();
        old.Version = 1;
        old.Accounts.Add(new AccountLink { PortfolioId = "b", TaxType = TaxTypes.Taxable, Owner = 0 });
        old.Accounts.Add(new AccountLink { PortfolioId = "i", TaxType = TaxTypes.PreTax, Owner = 0 });
        old.Accounts.Add(new AccountLink { PortfolioId = "j", TaxType = TaxTypes.PreTax, Owner = 2 });
        old.Normalize();
        Assert.Equal(AccountOwners.Joint, old.Accounts[0].Owner);
        Assert.Equal(AccountOwners.Primary, old.Accounts[1].Owner);
        Assert.Equal(AccountOwners.Primary, old.Accounts[2].Owner);
        Assert.Equal(3, old.Version); // migrated through version 2 (joint owners) to 3 (progressive setup)
    }

    [Fact]
    public void Rmd_FollowsTheOwnersAge()
    {
        // Ann (born 1950) is past her RMD age; Bo (born 1966) is decades away. The same IRA owned by each.
        var p = Retirees();
        double FirstRmd(int owner)
        {
            var acc = new List<AccountBalance> { new("ira", "IRA", TaxTypes.PreTax, owner, 500_000, null, 0.6, 0, 0.4, 0, [], true), new("cash", "Cash", TaxTypes.Cash, 2, 400_000, null, 0, 0, 0, 1, [], true) };
            var h = Household.Compile(p, acc, RetirementFixtures.Today);
            var rows = Projection.Run(h, Flat(h.Years), record: true).Rows!;
            return rows[1].RmdFull;   // 2027, a whole year
        }
        Assert.InRange(FirstRmd(0), 0.95 * 500_000 / Tables.RmdDivisor(77), 500_000 / Tables.RmdDivisor(77) + 1);   // the 2026 stub RMD came out first
        Assert.Equal(0, FirstRmd(1));
        // QCD eligibility follows the owner too: Bo's IRA can't give at 61.
    }

    [Fact]
    public void Survivor_StepUp_DependsOnOwner()
    {
        // Ann dies at the end of 2027 (age 77). A $1M taxable account with a $200k basis.
        var p = Retirees();
        double BasisShareAfter(int owner)
        {
            var acc = new List<AccountBalance>
            {
                new("tax", "Brokerage", TaxTypes.Taxable, owner, 1_000_000, 200_000, 0.6, 0, 0.4, 0, [], true),
            };
            var h = Household.Compile(p, acc, RetirementFixtures.Today, new Overrides { DeathAge = [77, null] });
            var rows = Projection.Run(h, Flat(h.Years), record: true).Rows!;
            var before = rows[1];   // 2027: Ann's death year (deaths happen at year end)
            var after = rows[2];
            Assert.True(before.EndBasis < before.EndTaxable * 0.5);
            return after.EndBasis / after.EndTaxable;
        }
        var own = BasisShareAfter(AccountOwners.Primary);      // the decedent's own: full step-up
        var joint = BasisShareAfter(AccountOwners.Joint);      // half step-up
        var spouse = BasisShareAfter(AccountOwners.Spouse);    // the survivor's own: no step-up
        Assert.True(own > 0.97, $"{own}");
        Assert.InRange(joint, 0.5, 0.7);
        Assert.True(spouse < 0.3, $"{spouse}");
    }

    [Fact]
    public void Survivor_RollsOverTheDecedentsIra()
    {
        var p = Retirees();
        var acc = new List<AccountBalance> { new("ira", "IRA", TaxTypes.PreTax, 0, 500_000, null, 0.6, 0, 0.4, 0, [], true), new("cash", "Cash", TaxTypes.Cash, 2, 400_000, null, 0, 0, 0, 1, [], true) };
        var h = Household.Compile(p, acc, RetirementFixtures.Today, new Overrides { DeathAge = [77, null] });
        var rows = Projection.Run(h, Flat(h.Years), record: true).Rows!;
        // After Ann's death the IRA is Bo's: RMDs stop until Bo's own RMD age.
        Assert.True(rows[1].RmdFull > 0);
        Assert.Equal(0, rows[2].RmdFull);
        Assert.True(rows[2].EndPretax > 0);
    }

    [Fact]
    public void Estate_ListsBeneficiariesPerOwner()
    {
        var p = RetirementFixtures.Couple();
        var res = Planner.Run(p, RetirementFixtures.Accounts(), RetirementFixtures.Today, new PlanOptions { Paths = 500, ComparePaths = 200, Quick = true });
        Assert.Contains(res.Estate.Checklist, c => c.Item.StartsWith("Dave's beneficiaries") && c.Item.Contains("Rollover IRA"));
        Assert.Contains(res.Estate.Checklist, c => c.Item.StartsWith("Sam's beneficiaries") && c.Item.Contains("Sam 401k"));
    }
}

public class SsImportTests
{
    [Fact]
    public void ParsesVisionRepliesAcrossPages()
    {
        var page1 = """{"asOf":"2026-10-01","name":"Dave","fraAge":67,"byAge":{"62":"$2,240","67":3200,"70":3968},"earnings":[]}""";
        var page2 = """Here you go: {"asOf":null,"byAge":{},"earnings":[{"year":2023,"amount":"160,200"},{"year":2024,"amount":168600}]}""";
        var r = SsImport.Parse([page1, page2], 1968);
        Assert.Equal(new DateOnly(2026, 10, 1), r.Statement.AsOf);
        Assert.Equal(2240, r.Statement.At62);
        Assert.Equal(3200, r.Statement.AtFra);
        Assert.Equal(3968, r.Statement.At70);
        Assert.Equal(2, r.Statement.Earnings.Count);
        Assert.Equal(3200, r.ImpliedPia);
        Assert.Equal("import", r.Statement.Source);
    }

    [Fact]
    public void FlagsFraMismatchAndUnreadable()
    {
        var r = SsImport.Parse(["""{"fraAge":66,"byAge":{"66":2000}}""", "not json"], 1968);
        Assert.Contains(r.Warnings, w => w.Contains("full retirement age"));
        Assert.Contains(r.Warnings, w => w.Contains("couldn't be read"));
    }

    [Fact]
    public void ParsesEarningsCsv()
    {
        var list = SsImport.ParseEarningsCsv("Year,Earnings\n2019, $54,000\n2020\t55000.50\n\"2021\",\"$60,000\"\njunk\n2020,56000");
        Assert.Equal(3, list.Count);
        Assert.Equal(56000, list.Single(e => e.Year == 2020).Amount);
        Assert.Equal(60000, list.Single(e => e.Year == 2021).Amount);
    }
}
