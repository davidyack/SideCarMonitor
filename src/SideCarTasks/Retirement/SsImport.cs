using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SideCarTasks.Retirement;

/// <summary>What a statement import read, for the review screen (nothing is saved until the user accepts it).</summary>
public sealed class SsImportResult
{
    public SsStatement Statement { get; set; } = new() { Source = "import" };
    public double? FraAge { get; set; }
    public string? Name { get; set; }
    public List<string> Warnings { get; set; } = [];
    /// <summary>The PIA these figures imply (for the review line).</summary>
    public double ImpliedPia { get; set; }
}

/// <summary>
/// Reading a my Social Security statement or benefits page: the Vision prompt, the parser for its JSON reply (merging
/// several pictures / PDF pages), and an earnings-record CSV parser. Unit tested.
/// </summary>
public static partial class SsImport
{
    public const string VisionPrompt = """
        This is a page of a U.S. Social Security statement or the my Social Security "plan for retirement" page.
        Extract only what is printed, as JSON with no commentary:
        {"asOf":"YYYY-MM-DD or null (statement date)","name":"the person's name or null","fraAge":"full retirement age as a number like 67 or 66.5, or null",
         "byAge":{"62":monthly dollars,...,"70":monthly dollars} (every claiming age with a projected monthly benefit; "fra" for the full-retirement-age figure if it isn't tied to a whole age),
         "earnings":[{"year":2019,"amount":taxed Social Security earnings}] (the earnings record table, Social Security column only, not Medicare)}
        Use numbers without $ or commas. Leave out anything not on this page (use {} or []). Never guess.
        """;

    /// <summary>Merges Vision replies (one per page) into one statement.</summary>
    public static SsImportResult Parse(IEnumerable<string> replies, int birthYear)
    {
        var res = new SsImportResult();
        var st = res.Statement;
        var any = false;
        foreach (var reply in replies)
        {
            if (Json(reply) is not JsonObject o) { res.Warnings.Add("One page couldn't be read."); continue; }
            any = true;
            if (Str(o["asOf"]) is { } d && DateOnly.TryParse(d, CultureInfo.InvariantCulture, out var date)) st.AsOf ??= date;
            res.Name ??= Str(o["name"]);
            if (Num(o["fraAge"]) is { } fa and >= 65 and <= 67) res.FraAge ??= fa;
            if (o["byAge"] is JsonObject by)
                foreach (var (k, v) in by)
                {
                    if (Num(v) is not { } amt || amt <= 0 || amt > 10000) continue;
                    if (k.Equals("fra", StringComparison.OrdinalIgnoreCase)) { st.AtFra = amt; continue; }
                    if (!double.TryParse(k, NumberStyles.Float, CultureInfo.InvariantCulture, out var age)) continue;
                    var whole = (int)Math.Floor(age);
                    if (Math.Abs(age - whole) > 0.01)
                    {
                        // A fractional age is the full retirement age (e.g. 66 and 10 months).
                        if (res.FraAge is null || Math.Abs(res.FraAge.Value - age) < 0.1) { st.AtFra = amt; res.FraAge ??= age; }
                        continue;
                    }
                    if (whole is < 62 or > 70) continue;
                    st.ByAge[whole] = amt;
                }
            if (o["earnings"] is JsonArray earn)
                foreach (var e in earn.OfType<JsonObject>())
                    if (Num(e["year"]) is { } y && Num(e["amount"]) is { } a && y is >= 1951 and <= 2100 && a >= 0)
                        if (!st.Earnings.Any(x => x.Year == (int)y)) st.Earnings.Add(new EarningsYear { Year = (int)y, Amount = a });
        }
        st.Earnings = st.Earnings.OrderBy(e => e.Year).ToList();
        var fraYears = SocialSecurity.FraMonths(birthYear) / 12.0;
        if (st.ByAge.TryGetValue(62, out var a62)) { st.At62 = a62; st.ByAge.Remove(62); }
        if (st.ByAge.TryGetValue(70, out var a70)) { st.At70 = a70; st.ByAge.Remove(70); }
        if (st.AtFra <= 0 && Math.Abs(fraYears - Math.Round(fraYears)) < 0.01 && st.ByAge.TryGetValue((int)Math.Round(fraYears), out var af)) st.AtFra = af;
        if (!any) res.Warnings.Add("Nothing could be read. Try a sharper screenshot of the benefits page.");
        else if (st.At62 + st.AtFra + st.At70 <= 0 && st.ByAge.Count == 0 && st.Earnings.Count == 0) res.Warnings.Add("No benefit amounts or earnings were found on these pages.");
        if (res.FraAge is { } f && Math.Abs(f - fraYears) > 0.05) res.Warnings.Add($"The statement's full retirement age ({f:0.##}) doesn't match the birth year in the profile ({fraYears:0.##}): check the birth date.");
        var zeros = st.Earnings.Count(e => e.Amount == 0 && e.Year < DateTime.Today.Year - 1);
        if (zeros > 0 && st.Earnings.Count >= 10) res.Warnings.Add($"{zeros} year{(zeros == 1 ? "" : "s")} of the earnings record show $0; if you worked then, ask SSA to correct the record.");
        var (pia, notes) = SsInputs.PiaFromStatement(st, birthYear);
        res.ImpliedPia = Math.Round(pia);
        res.Warnings.AddRange(notes);
        return res;
    }

    /// <summary>Earnings record from pasted text or a CSV: one year and amount per line ("2019, $54,000" or "2019\t54000").</summary>
    public static List<EarningsYear> ParseEarningsCsv(string text)
    {
        var list = new List<EarningsYear>();
        foreach (var raw in (text ?? "").Split('\n'))
        {
            var m = LineRx().Match(raw);
            if (!m.Success) continue;
            var year = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var amt = double.Parse(m.Groups[2].Value.Replace(",", ""), CultureInfo.InvariantCulture);
            if (year is < 1951 or > 2100) continue;
            list.RemoveAll(e => e.Year == year);
            list.Add(new EarningsYear { Year = year, Amount = amt });
        }
        return list.OrderBy(e => e.Year).ToList();
    }

    [GeneratedRegex(@"^\s*""?((?:19|20)\d\d)""?\s*[,;\t ]\s*""?\$?\s*([\d,]+(?:\.\d+)?)")]
    private static partial Regex LineRx();

    private static JsonNode? Json(string reply)
    {
        var s = reply ?? "";
        var a = s.IndexOf('{'); var b = s.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try { return JsonNode.Parse(s[a..(b + 1)]); } catch (JsonException) { return null; }
    }

    private static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) && s != "null" ? s.Trim() : null;

    private static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s.Replace("$", "").Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) return x;
        return null;
    }
}
