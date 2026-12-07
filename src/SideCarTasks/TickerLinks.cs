using System.Text.RegularExpressions;

namespace SideCarTasks;

/// <summary>A ticker found in text: where it is (the characters to make tappable, a cashtag's "$" included) and the symbol.</summary>
public sealed record TickerSpan(int Start, int Length, string Symbol);

/// <summary>
/// Finds stock tickers in free text so the apps can make them tappable (unit tested; the phone's <c>TickerLinks.kt</c>
/// mirrors it). Rules:
/// <list type="bullet">
/// <item>"$TSLA" cashtags always (1-5 letters, optional class suffix like ".B").</item>
/// <item>"NASDAQ: NVDA" / "NYSE:BRK.B" style always.</item>
/// <item>"(NVDA)" when the symbol is known, or when it's 2-5 letters, not a finance acronym or common word, and not the
/// initials of the words just before it ("Required Minimum Distribution (RMD)" is an acronym, not a ticker).</item>
/// <item>A bare all-caps word (2-5 letters, optional ".A"/"-B") only when it's in the known set (held, monitored,
/// pitched / watched, the ETFs SectorMap knows, the market strip), not a finance acronym or common word, and the line
/// isn't shouting (mostly upper-case words).</item>
/// </list>
/// Never inside URLs, e-mail addresses, `code` spans / fenced blocks or [markdown link](text).
/// </summary>
public static class TickerLinks
{
    /// <summary>Finance / everyday acronyms that are never tickers unless written as a cashtag (even when "known").</summary>
    public static readonly IReadOnlySet<string> NeverTickers = new HashSet<string>(StringComparer.Ordinal)
    {
        "I", "A", "IRA", "IRAS", "ETF", "ETFS", "CPA", "CD", "CDS", "SS", "SSA", "RMD", "RMDS", "QCD", "QCDS", "HSA", "IRMAA", "AGI", "MAGI",
        "LTCG", "STCG", "NIIT", "CEO", "CFO", "CTO", "COO", "AI", "US", "USA", "USD", "EUR", "GBP", "ET", "EST", "EDT", "PT", "PST", "PDT", "CT",
        "MT", "UTC", "GMT", "AM", "PM", "OK", "FRA", "PIA", "SSDI", "SSI", "LTC", "YTD", "MTD", "QTD", "TTM", "PE", "EPS", "ROI", "ROE", "ROA",
        "GDP", "CPI", "PPI", "PCE", "FOMC", "FED", "SEC", "IRS", "FDIC", "SIPC", "IPO", "M&A", "TBD", "FYI", "ASAP", "FAQ", "API", "URL",
        "PDF", "CSV", "JSON", "HTML", "HTTP", "UI", "UX", "IT", "HR", "PR", "QA", "KPI", "OKR", "ESG", "REIT", "REITS", "MLP", "MLPS",
        "ATM", "OTM", "ITM", "IV", "OI", "DTE", "NAV", "AUM", "APY", "APR", "YOY", "QOQ", "MOM", "EOD", "EOM", "EOY", "Q1", "Q2", "Q3", "Q4",
        "FY", "H1", "H2", "LLC", "INC", "LTD", "CO", "CORP", "NYSE", "NASDAQ", "AMEX", "OTC", "CBOE", "SP", "DJIA", "VAR", "CVAR", "DCA",
        "TLH", "RSU", "RSUS", "ESPP", "ISO", "NSO", "AMT", "W2", "K1", "SEP", "SIMPLE", "TSP", "FSA", "HDHP", "ACA", "COLA", "PMI", "HELOC",
        "LTV", "DTI", "FICO", "UK", "EU", "UN", "NATO", "OPEC", "NA", "N/A", "TV", "PC", "OS", "ID", "PIN", "SMS", "GPS", "EV", "EVS", "GPU",
        "CPU", "SAAS", "B2B", "B2C", "LLM", "GPT", "ML", "AR", "VR", "IOT", "CRM", "ERP", "MVP", "RD", "PMC", "CTC", "MCP", "SDK",
        "WSJ", "CNBC", "NYT", "FT",
    };

    /// <summary>Common English words written in capitals for emphasis; not tickers when bare (a cashtag, "(ALL)" or
    /// "NYSE: ALL" still is).</summary>
    public static readonly IReadOnlySet<string> CommonWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "AN", "AS", "AT", "BE", "BY", "DO", "GO", "HE", "IF", "IN", "IS", "ME", "MY", "NO", "OF", "ON", "OR", "SO", "TO", "UP", "WE",
        "ALL", "AND", "ANY", "ARE", "BUT", "CAN", "DID", "FOR", "GET", "GOT", "HAS", "HAD", "HER", "HIM", "HIS", "HOW", "ITS", "LET",
        "MAY", "NEW", "NOT", "NOW", "OLD", "ONE", "OUR", "OUT", "OWN", "PUT", "SAY", "SEE", "SHE", "THE", "TOO", "TWO", "USE", "WAS",
        "WAY", "WHO", "WHY", "YES", "YET", "YOU", "BIG", "LOW", "HIGH", "KEY", "REAL", "SAFE", "FAST", "NEXT", "LAST", "BEST", "GOOD",
        "MOST", "MORE", "LESS", "ONLY", "JUST", "ALSO", "VERY", "MUST", "WILL", "WITH", "FROM", "THAT", "THIS", "THEY", "THEM", "THEN",
        "WHAT", "WHEN", "OPEN", "HOLD", "SELL", "BUY", "CASH", "PLAN", "NOTE", "LOVE", "LIFE", "HOME", "CAR", "CARS", "FUN", "PLAY",
        "TRUE", "FALSE", "NONE", "NULL", "STOP", "DONE", "WARN", "INFO", "HELP", "EDIT", "SAVE", "SEND", "RISK", "GAIN", "LOSS", "DATA",
        "WIN", "WINS", "NICE", "COST", "RUN", "TECH", "GROW", "HUGE", "BOTH", "EACH", "EVER", "MANY", "MUCH", "SOME", "SUCH", "WELL",
    };

    private const string Sym = @"[A-Za-z]{1,5}(?:[.\-][A-Za-z])?";

    private static readonly Regex Excluded = new(
        @"```[\s\S]*?(```|$)|`[^`\n]*`|\[[^\]\n]*\]\([^)\s]*\)|\b(?:https?://|www\.)[^\s<>()]+|[\w.+\-]+@[\w\-]+\.[\w.\-]+",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    private static readonly Regex Cashtag = new(@"(?<![\w$&/@#])\$(" + Sym + @")(?![\w&/])", RegexOptions.CultureInvariant);

    private static readonly Regex Exchange = new(
        @"\b(?:NASDAQ|Nasdaq|NYSE(?:\s?Arca|ARCA|\s?American)?|AMEX|BATS|CBOE|Cboe|OTC|OTCMKTS|TSX)\s*:\s*([A-Z]{1,5}(?:[.\-][A-Z])?)(?![\w&/])",
        RegexOptions.CultureInvariant);

    private static readonly Regex Paren = new(@"\(\s*([A-Z]{1,5}(?:[.\-][A-Z])?)\s*\)", RegexOptions.CultureInvariant);

    private static readonly Regex Bare = new(@"(?<![\w$&/@#.\-])([A-Z]{2,5}(?:[.\-][A-Z])?)(?![\w&/@]|[.\-][A-Za-z0-9])", RegexOptions.CultureInvariant);

    private static readonly Regex Word = new(@"[A-Za-z][A-Za-z'&]*", RegexOptions.CultureInvariant);

    /// <summary>The tickers in <paramref name="text"/>, in order, never overlapping. <paramref name="known"/> is matched
    /// case-insensitively and with "." and "-" class separators treated alike.</summary>
    public static IReadOnlyList<TickerSpan> Find(string? text, IEnumerable<string>? known)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var knownSet = KnownSet(known);
        var blocked = new bool[text.Length];
        foreach (Match m in Excluded.Matches(text))
            for (var i = m.Index; i < m.Index + m.Length; i++) blocked[i] = true;
        var found = new List<TickerSpan>();
        var taken = new bool[text.Length];

        bool Free(int start, int length)
        {
            for (var i = start; i < start + length; i++) if (blocked[i] || taken[i]) return false;
            return true;
        }
        void Add(int start, int length, string symbol)
        {
            if (!Free(start, length)) return;
            for (var i = start; i < start + length; i++) taken[i] = true;
            found.Add(new TickerSpan(start, length, symbol));
        }

        foreach (Match m in Cashtag.Matches(text))
            Add(m.Index, m.Length, Canonical(m.Groups[1].Value, knownSet));
        foreach (Match m in Exchange.Matches(text))
        {
            var g = m.Groups[1];
            if (NeverTickers.Contains(g.Value)) continue;
            Add(g.Index, g.Length, Canonical(g.Value, knownSet));
        }
        foreach (Match m in Paren.Matches(text))
        {
            var g = m.Groups[1];
            var s = g.Value;
            if (NeverTickers.Contains(s)) continue;
            var isKnown = Lookup(s, knownSet) is not null;
            if (!isKnown && (s.Length < 2 || CommonWords.Contains(s) || IsAcronymOfPrecedingWords(text, m.Index, s))) continue;
            Add(g.Index, g.Length, Canonical(s, knownSet));
        }
        if (knownSet.Count > 0)
        {
            foreach (Match m in Bare.Matches(text))
            {
                var s = m.Groups[1].Value;
                if (NeverTickers.Contains(s) || CommonWords.Contains(s)) continue;
                if (Lookup(s, knownSet) is not { } k) continue;
                if (Shouting(text, m.Index)) continue;
                Add(m.Index, m.Length, k);
            }
        }
        found.Sort((a, b) => a.Start.CompareTo(b.Start));
        return found;
    }

    /// <summary>The distinct symbols in the text (for prefetching briefs).</summary>
    public static IReadOnlyList<string> Symbols(string? text, IEnumerable<string>? known) =>
        Find(text, known).Select(s => s.Symbol).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Upper-cased, "-" class separators written as "." (Tradier's form, e.g. BRK.B).</summary>
    public static string Normalize(string symbol) => symbol.Trim().TrimStart('$').ToUpperInvariant().Replace('-', '.');

    private static Dictionary<string, string> KnownSet(IEnumerable<string>? known)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (known is null) return d;
        foreach (var k in known)
        {
            if (string.IsNullOrWhiteSpace(k)) continue;
            var up = k.Trim().ToUpperInvariant();
            d.TryAdd(Normalize(up), up);
        }
        return d;
    }

    private static string? Lookup(string s, Dictionary<string, string> known) => known.GetValueOrDefault(Normalize(s));

    private static string Canonical(string s, Dictionary<string, string> known) => Lookup(s, known) ?? Normalize(s);

    /// <summary>"Required Minimum Distribution (RMD)": the letters are the initials of the words right before it.</summary>
    public static bool IsAcronymOfPrecedingWords(string text, int parenIndex, string symbol)
    {
        var letters = symbol.Where(char.IsLetter).ToArray();
        var before = text[..parenIndex];
        var words = Word.Matches(before).Select(m => m.Value).ToList();
        // Skip small joining words ("of", "and", "the", "for") when matching initials.
        var meaningful = words.Where(w => w.Length > 3 || char.IsUpper(w[0])).ToList();
        foreach (var list in new[] { words, meaningful })
        {
            if (list.Count < letters.Length) continue;
            var tail = list.Skip(list.Count - letters.Length).ToList();
            if (tail.Select((w, i) => char.ToUpperInvariant(w[0]) == letters[i]).All(x => x)) return true;
        }
        // A single word whose capitals spell it ("PowerShell (PS)", "LinkedIn (LI)").
        if (words.Count > 0)
        {
            var caps = new string(words[^1].Where(char.IsUpper).ToArray());
            if (caps.Length >= 2 && caps == new string(letters)) return true;
        }
        return false;
    }

    /// <summary>The line around this position is mostly upper-case words (a shouted title): bare matches are skipped.</summary>
    private static bool Shouting(string text, int index)
    {
        var start = text.LastIndexOf('\n', Math.Max(0, index - 1)) + 1;
        var end = text.IndexOf('\n', index);
        if (end < 0) end = text.Length;
        var words = Word.Matches(text[start..end]).Select(m => m.Value).Where(w => w.Length >= 2).ToList();
        if (words.Count < 4) return false;
        var upper = words.Count(w => w.All(c => !char.IsLetter(c) || char.IsUpper(c)));
        return upper * 10 >= words.Count * 6;
    }
}
