using System.Text.RegularExpressions;

namespace Folio.Writer.Core.AuthorStudio;

public enum ProseIssueKind
{
    VeryHardSentence,
    HardSentence,
    StickySentence,
    PassiveVoice,
    Adverb,
    FilterWord,
    ProximityEcho,
    DialogueTag
}

public sealed record ProseIssue(
    ProseIssueKind Kind,
    string Badge,
    string Excerpt,
    string Advice,
    string SceneTitle,
    string SceneId = "",
    int StartOffset = -1,
    int Length = 0);

public sealed record SentenceLengthPoint(
    int Index,
    int WordCount,
    double GluePercent,
    bool IsHard,
    bool IsVeryHard,
    string SceneId = "",
    string SceneTitle = "",
    string Excerpt = "");

public sealed record WordFrequencyItem(string Word, int Count);

public sealed record ProseDiagnosticsReport(
    int TotalWords,
    int SentenceCount,
    double AvgWordsPerSentence,
    double FleschReadingEase,
    double FleschKincaidGrade,
    int HardSentences,
    int VeryHardSentences,
    int StickySentences,
    double AvgGluePercent,
    int PassiveVoiceCount,
    int AdverbCount,
    int FilterWordCount,
    int EchoCount,
    double DialoguePercent,
    int DialogueTagCount,
    IReadOnlyList<WordFrequencyItem> TopOverusedWords,
    IReadOnlyList<SentenceLengthPoint> PacingPoints,
    IReadOnlyList<ProseIssue> Issues);

/// <summary>
/// Offline deterministic prose diagnostics engine rivaling ProWritingAid, Hemingway Editor,
/// and SmartEdit: Sticky Sentences (Glue Word %), Passive Voice, -ly Adverb & Filter-Word Hunter,
/// Proximity Echoes, Dialogue-to-Narration Ratio, Dialogue Tag audit, and Sentence Pacing Graph.
/// </summary>
public static partial class ProseDiagnosticsEngine
{
    [GeneratedRegex(@"[""“]([^""”]+)[""”]")]
    private static partial Regex DialogueQuoteRegex();

    [GeneratedRegex(@"\b(was|were|is|are|been|being|be|got|get)\s+(?:(?:not|very|quite|also|never|always|already|\w+ly)\s+){0,2}([a-z]{3,}(?:ed|en|wn|nt|lt|pt|ht))\b", RegexOptions.IgnoreCase)]
    private static partial Regex PassiveRegex();

    [GeneratedRegex(@"\b([A-Za-z]{4,}ly)\b")]
    private static partial Regex AdverbRegex();

    [GeneratedRegex(@"[""”]\s*(?:,|\.|!|\?)?\s*(?:he|she|they|[A-Z][a-z]+)\s+(said|asked|replied|whispered|shouted|muttered|exclaimed|snapped|hissed|growled|sighed|laughed|yelled|screamed|retorted|demanded)(?:\s+([a-z]+ly))?", RegexOptions.IgnoreCase)]
    private static partial Regex DialogueTagRegex();

    private static readonly HashSet<string> GlueWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "a","about","above","after","again","against","all","am","an","and","any","are","as","at","be","because","been","before","being","below","between","both","but","by","can","could","did","do","does","doing","down","during","each","few","for","from","further","had","has","have","having","he","her","here","hers","herself","him","himself","his","how","i","if","in","into","is","it","its","itself","just","me","might","more","most","must","my","myself","no","nor","not","now","of","off","on","once","only","or","other","our","ours","ourselves","out","over","own","same","shall","she","should","so","some","such","than","that","the","their","theirs","them","themselves","then","there","these","they","this","those","through","to","too","under","until","up","very","was","we","were","what","when","where","which","while","who","whom","why","will","with","would","you","your","yours","yourself","yourselves","get","got","make","made","go","went","gone","really","actually","basically","perhaps","maybe"
    };

    private static readonly HashSet<string> NonAdverbLyWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "family","only","early","daily","weekly","monthly","yearly","friendly","lonely","lovely","likely","unlikely","ugly","holy","silly","belly","jelly","rally","alley","valley","trolley","folly","bully","lily","july","italy","emily","reply","supply","apply","multiply","rely","fly","sky","sly","shy","dry","fry","cry","try","ply","assembly","anomaly","monopoly","butterfly","firefly","orderly","elderly","costly","deadly","ghostly","ghastly","worldly","heavenly","earthly","manly","womanly","brotherly","sisterly","motherly","fatherly","timely","untimely","chilly","hilly","oily","curly","burly","surly","pearly"
    };

    private static readonly HashSet<string> FilterWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "felt","saw","heard","seemed","realized","noticed","watched","decided","wondered","knew","thought","appeared","looked","suddenly","just","very","really","quite","rather","somewhat","began","started"
    };

    public static ProseDiagnosticsReport Analyze(IEnumerable<(string SceneTitle, string Text)> scenes)
        => AnalyzeWithIds(scenes.Select(s => ("", s.SceneTitle, s.Text)));

    public static ProseDiagnosticsReport AnalyzeBook(BookProject book)
        => AnalyzeWithIds(book.ActiveScenes.Select(s => (s.Id, s.Title, s.Content)));

    public static ProseDiagnosticsReport AnalyzeScene(BookSceneNode scene)
        => AnalyzeWithIds([(scene.Id, scene.Title, scene.Content)]);

    public static ProseDiagnosticsReport AnalyzeWithIds(IEnumerable<(string SceneId, string SceneTitle, string Text)> scenes)
    {
        var issues = new List<ProseIssue>();
        var pacing = new List<SentenceLengthPoint>();
        var contentWordFreq = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        int totalWords = 0, sentenceIdx = 0, hard = 0, veryHard = 0, sticky = 0;
        int passiveCount = 0, adverbCount = 0, filterCount = 0, echoCount = 0, dialogueWords = 0, tagCount = 0;
        double totalGluePct = 0;
        int totalSyllables = 0;
        const int maxIssues = 240;
        const int maxPacing = 160;

        foreach (var (sceneId, sceneTitle, rawText) in scenes)
        {
            if (string.IsNullOrWhiteSpace(rawText)) continue;

            // Dialogue ratio & tags
            foreach (Match dm in DialogueQuoteRegex().Matches(rawText))
                dialogueWords += BookSceneNode.CountWords(dm.Groups[1].Value);

            foreach (Match tm in DialogueTagRegex().Matches(rawText))
            {
                tagCount++;
                var verb = tm.Groups[1].Value;
                var adv = tm.Groups[2].Value;
                if (!string.IsNullOrEmpty(adv) || (!verb.Equals("said", StringComparison.OrdinalIgnoreCase) && !verb.Equals("asked", StringComparison.OrdinalIgnoreCase)))
                {
                    if (issues.Count < maxIssues)
                        issues.Add(new ProseIssue(ProseIssueKind.DialogueTag, "DIALOGUE", tm.Value.Trim(),
                            string.IsNullOrEmpty(adv) ? $"Exotic dialogue tag '{verb}' — consider letting action beat or 'said' carry the line." : $"Adverb dialogue tag '{verb} {adv}' — show emotion through action instead.",
                            sceneTitle, sceneId, tm.Index, tm.Length));
                }
            }

            // Proximity Echo detection (40-word sliding window for non-glue words >= 5 chars)
            var allWordTokens = ExtractWordTokens(rawText);
            var lastSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < allWordTokens.Count; i++)
            {
                var (w, wStart, wLen) = allWordTokens[i];
                totalWords++;
                totalSyllables += CountSyllables(w);

                if (w.Length >= 5 && !GlueWords.Contains(w))
                {
                    contentWordFreq[w] = contentWordFreq.GetValueOrDefault(w, 0) + 1;
                    if (lastSeen.TryGetValue(w, out var prevIdx) && i - prevIdx <= 40 && i - prevIdx > 1)
                    {
                        echoCount++;
                        if (issues.Count < maxIssues && echoCount <= 32)
                            issues.Add(new ProseIssue(ProseIssueKind.ProximityEcho, "ECHO", w, $"'{w}' repeated within {i - prevIdx} words — vary wording if unintentional.", sceneTitle, sceneId, wStart, wLen));
                    }
                    lastSeen[w] = i;
                }

                if (FilterWords.Contains(w))
                {
                    filterCount++;
                    if (issues.Count < maxIssues && filterCount <= 32)
                        issues.Add(new ProseIssue(ProseIssueKind.FilterWord, "FILTER", w, $"Filter/crutch word '{w}' — consider direct sensory action.", sceneTitle, sceneId, wStart, wLen));
                }
            }

            // Passive voice
            foreach (Match pm in PassiveRegex().Matches(rawText))
            {
                passiveCount++;
                if (issues.Count < maxIssues && passiveCount <= 32)
                    issues.Add(new ProseIssue(ProseIssueKind.PassiveVoice, "PASSIVE", pm.Value, "Passive construction — rewrite in active voice for punchier prose.", sceneTitle, sceneId, pm.Index, pm.Length));
            }

            // Adverbs (-ly)
            foreach (Match am in AdverbRegex().Matches(rawText))
            {
                var w = am.Groups[1].Value;
                if (NonAdverbLyWords.Contains(w)) continue;
                adverbCount++;
                if (issues.Count < maxIssues && adverbCount <= 32)
                    issues.Add(new ProseIssue(ProseIssueKind.Adverb, "ADVERB", w, $"Weak -ly adverb '{w}' — consider a stronger standalone verb.", sceneTitle, sceneId, am.Index, am.Length));
            }

            // Sentence-level Hemingway & Sticky Sentence analysis
            var sentSearchPos = 0;
            var sentences = Regex.Split(rawText, @"(?<=[\.!\?])\s+");
            foreach (var rawSent in sentences)
            {
                var s = rawSent.Trim();
                if (s.Length < 4) continue;
                var sentOffset = rawText.IndexOf(s, sentSearchPos, StringComparison.Ordinal);
                if (sentOffset >= 0) sentSearchPos = sentOffset + s.Length;
                var sWords = ExtractWords(s);
                if (sWords.Count < 2) continue;

                sentenceIdx++;
                var glueCount = sWords.Count(w => GlueWords.Contains(w));
                var gluePct = sWords.Count > 0 ? (glueCount * 100.0 / sWords.Count) : 0;
                totalGluePct += gluePct;

                var isVeryHard = sWords.Count >= 35;
                var isHard = !isVeryHard && sWords.Count >= 25;
                if (isVeryHard) veryHard++;
                else if (isHard) hard++;

                if (sWords.Count >= 10 && gluePct >= 48.0)
                {
                    sticky++;
                    if (issues.Count < maxIssues && sticky <= 32)
                        issues.Add(new ProseIssue(ProseIssueKind.StickySentence, "STICKY", Truncate(s, 86),
                            $"Glue index {gluePct:0}% ({glueCount}/{sWords.Count} glue words) — trim filler to speed up flow.", sceneTitle, sceneId, sentOffset, s.Length));
                }

                if (isVeryHard && issues.Count < maxIssues)
                    issues.Add(new ProseIssue(ProseIssueKind.VeryHardSentence, "VERY HARD", Truncate(s, 86), $"{sWords.Count} words — split into two crisper sentences.", sceneTitle, sceneId, sentOffset, s.Length));
                else if (isHard && issues.Count < maxIssues && hard <= 32)
                    issues.Add(new ProseIssue(ProseIssueKind.HardSentence, "HARD", Truncate(s, 86), $"{sWords.Count} words — consider tightening clause density.", sceneTitle, sceneId, sentOffset, s.Length));

                if (pacing.Count < maxPacing)
                    pacing.Add(new SentenceLengthPoint(sentenceIdx, sWords.Count, Math.Round(gluePct, 1), isHard, isVeryHard, sceneId, sceneTitle, Truncate(s, 72)));
            }
        }

        var safeSent = Math.Max(1, sentenceIdx);
        var safeWords = Math.Max(1, totalWords);
        var avgWps = totalWords / (double)safeSent;
        var avgSpw = totalSyllables / (double)safeWords;
        var flesch = Math.Clamp(206.835 - 1.015 * avgWps - 84.6 * avgSpw, 0, 100);
        var fkGrade = Math.Clamp(0.39 * avgWps + 11.8 * avgSpw - 15.59, 1, 18);
        var avgGlue = sentenceIdx > 0 ? totalGluePct / sentenceIdx : 0;
        var dialoguePct = totalWords > 0 ? Math.Clamp(dialogueWords * 100.0 / totalWords, 0, 100) : 0;

        var topOverused = contentWordFreq
            .Where(kv => kv.Value >= 3)
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .Select(kv => new WordFrequencyItem(kv.Key, kv.Value))
            .ToList();

        return new ProseDiagnosticsReport(
            totalWords,
            sentenceIdx,
            Math.Round(avgWps, 1),
            Math.Round(flesch, 1),
            Math.Round(fkGrade, 1),
            hard,
            veryHard,
            sticky,
            Math.Round(avgGlue, 1),
            passiveCount,
            adverbCount,
            filterCount,
            echoCount,
            Math.Round(dialoguePct, 1),
            tagCount,
            topOverused,
            pacing,
            issues);
    }

    private static List<(string Word, int Start, int Length)> ExtractWordTokens(string text)
    {
        var list = new List<(string, int, int)>();
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isChar = i < text.Length && (char.IsLetter(text[i]) || text[i] == '\'');
            if (isChar)
            {
                if (start < 0) start = i;
            }
            else if (start >= 0)
            {
                var raw = text[start..i];
                var trimmed = raw.Trim('\'');
                if (trimmed.Length > 0)
                {
                    var leadTrim = raw.IndexOf(trimmed[0]);
                    list.Add((trimmed, start + Math.Max(0, leadTrim), trimmed.Length));
                }
                start = -1;
            }
        }
        return list;
    }

    private static List<string> ExtractWords(string text)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        foreach (var ch in text)
        {
            if (char.IsLetter(ch) || ch == '\'') cur.Append(ch);
            else if (cur.Length > 0)
            {
                var w = cur.ToString().Trim('\'');
                if (w.Length > 0) list.Add(w);
                cur.Clear();
            }
        }
        if (cur.Length > 0)
        {
            var w = cur.ToString().Trim('\'');
            if (w.Length > 0) list.Add(w);
        }
        return list;
    }

    private static int CountSyllables(string word)
    {
        var w = word.ToLowerInvariant().Trim('\'');
        if (w.Length <= 3) return 1;
        var count = 0;
        var prevV = false;
        foreach (var ch in w)
        {
            var isV = ch is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';
            if (isV && !prevV) count++;
            prevV = isV;
        }
        if (w.EndsWith('e') && count > 1) count--;
        return Math.Max(1, count);
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "…";
}
