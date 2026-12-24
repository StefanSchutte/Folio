using System.Globalization;
using Folio.Writer.Core.Models;

namespace Folio.Writer.Core.AuthorStudio;

public enum BookNodeKind
{
    Chapter,
    Scene,
    FrontMatter,
    BackMatter,
    ResearchLink
}

public enum SceneStatus
{
    Outline,
    FirstDraft,
    Revised,
    Final
}

public enum StoryEntityKind
{
    Character,
    Location,
    Faction,
    Item,
    ResearchSource
}

public sealed record BookSnapshot(
    string Id,
    string Title,
    DateTimeOffset CreatedUtc,
    string Content,
    int WordCount);

public sealed class BookSceneNode
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string? ParentId { get; set; }
    public BookNodeKind Kind { get; set; } = BookNodeKind.Scene;
    public string Title { get; set; } = "Untitled Scene";
    public string Synopsis { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public SceneStatus Status { get; set; } = SceneStatus.FirstDraft;
    public string LabelColorHex { get; set; } = "#6366F1";
    public string PovCharacter { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string StoryDate { get; set; } = string.Empty;
    public int TargetWords { get; set; } = 1500;
    public string Notes { get; set; } = string.Empty;
    public string? ResearchFilePath { get; set; }
    public bool IsTrashed { get; set; }
    public List<BookSnapshot> Snapshots { get; set; } = [];

    public int WordCount => CountWords(Content);

    public string StatusLabel => Status switch
    {
        SceneStatus.Outline => "OUTLINE",
        SceneStatus.Revised => "REVISED",
        SceneStatus.Final => "FINAL",
        _ => "FIRST DRAFT"
    };

    public string StatusColorHex => Status switch
    {
        SceneStatus.Outline => "#F59E0B",
        SceneStatus.Revised => "#2DD4BF",
        SceneStatus.Final => "#10B981",
        _ => "#6366F1"
    };

    public bool IsChapter => Kind == BookNodeKind.Chapter;
    public bool IsFrontOrBackMatter => Kind is BookNodeKind.FrontMatter or BookNodeKind.BackMatter;

    public string KindBadge => Kind switch
    {
        BookNodeKind.Chapter => "CH",
        BookNodeKind.FrontMatter => "FRONT",
        BookNodeKind.BackMatter => "BACK",
        _ => "SCENE"
    };

    public static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;
        var count = 0;
        var inWord = false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (!inWord) { count++; inWord = true; }
            }
            else if (ch is not ('\'' or '-'))
            {
                inWord = false;
            }
        }
        return count;
    }
}

public sealed class StoryEntity
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public StoryEntityKind Kind { get; set; } = StoryEntityKind.Character;
    public string Name { get; set; } = "New Character";
    public string Aliases { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string Traits { get; set; } = string.Empty;
    public string ArcNotes { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#2DD4BF";
    public string? LinkedFilePath { get; set; }
}

public sealed record StoryRelation(
    string Id,
    string SourceEntityId,
    string TargetEntityId,
    string Label);

public sealed class PlotBeat
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string Plotline { get; set; } = "Main Plot";
    public int ChapterIndex { get; set; } = 1;
    public string Title { get; set; } = "Beat";
    public string Description { get; set; } = string.Empty;
    public string? LinkedSceneId { get; set; }
    public string ColorHex { get; set; } = "#6366F1";
}

public sealed class WritingGoalSettings
{
    public int ManuscriptTargetWords { get; set; } = 80000;
    public int DailyTargetWords { get; set; } = 1500;
    public string DeadlineIso { get; set; } = DateTime.Today.AddDays(60).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public Dictionary<string, int> DailyWordLog { get; set; } = new(StringComparer.Ordinal);

    public int TodayWords
    {
        get
        {
            var key = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return DailyWordLog.GetValueOrDefault(key, 0);
        }
    }

    public int ComputeStreakDays()
    {
        var streak = 0;
        var day = DateTime.Today;
        while (true)
        {
            var key = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (DailyWordLog.TryGetValue(key, out var w) && w > 0)
            {
                streak++;
                day = day.AddDays(-1);
            }
            else
            {
                break;
            }
        }
        return streak;
    }

    public void RecordSessionWords(int deltaWords)
    {
        if (deltaWords <= 0) return;
        var key = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        DailyWordLog[key] = DailyWordLog.GetValueOrDefault(key, 0) + deltaWords;
    }
}

public sealed class BookCompileSettings
{
    public string AuthorName { get; set; } = Environment.UserName;
    public string Subtitle { get; set; } = string.Empty;
    public string Isbn { get; set; } = string.Empty;
    public string Publisher { get; set; } = "Folio Press";
    public string Language { get; set; } = "en";
    public string CopyrightYear { get; set; } = DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);
    public string Dedication { get; set; } = string.Empty;
    public string Epigraph { get; set; } = string.Empty;
    public string Acknowledgements { get; set; } = string.Empty;
    public string AboutAuthor { get; set; } = string.Empty;
    public string ThemeName { get; set; } = "Classic Literary";
    public string TrimSize { get; set; } = "6x9";
    public bool UseDropCaps { get; set; } = true;
    public bool IncludeToc { get; set; } = true;
    public string SceneBreakOrnament { get; set; } = "✦  ✦  ✦";
    public string? CoverImagePath { get; set; }
    public string BodyFont { get; set; } = "Georgia";
    public double BodyFontSizePt { get; set; } = 10.5;
    public double LineSpacing { get; set; } = 1.45;
    public double InsideGutterPt { get; set; } = 54.0;
    public double OutsideMarginPt { get; set; } = 42.0;
    public double FirstLineIndentPt { get; set; } = 18.0;
}

public sealed record EntityMention(string SceneId, string SceneTitle, int Count);
public sealed record CharacterMatrixCell(string SceneId, string SceneTitle, int Hits, bool IsPov)
{
    public string Display => Hits > 0 ? (IsPov ? $"★{Hits}" : Hits.ToString(CultureInfo.InvariantCulture)) : (IsPov ? "★" : "·");
    public string CellBgHex => IsPov ? "#332DD4BF" : (Hits > 0 ? "#2A6366F1" : "Transparent");
}
public sealed record CharacterMatrixRow(string EntityId, string CharacterName, int TotalAppearances, IReadOnlyList<CharacterMatrixCell> Cells);
public sealed record SnapshotDiffLine(string Kind, string SnapshotText, string CurrentText)
{
    public string Badge => Kind switch { "Added" => "+", "Removed" => "−", "Changed" => "~", _ => "=" };
    public string RowBgHex => Kind switch { "Added" => "#1F10B981", "Removed" => "#24EF4444", "Changed" => "#22F59E0B", _ => "Transparent" };
}
public sealed record TimelineWarning(string SceneId, string SceneTitle, string StoryDate, string Message);
public sealed record ManuscriptSearchHit(string SceneId, string SceneTitle, int Index, int Length, string Snippet);

/// <summary>
/// Full professional book / long-form manuscript project (.fbook) powering Folio Writer's
/// Author Studio mode (Scrivener Binder + Corkboard + Snapshots + Plottr Plot Grid +
/// Campfire Story Bible + Dabble Goals + Atticus/Vellum Compile).
/// </summary>
public sealed class BookProject
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N")[..10];
    public string Title { get; set; } = "Untitled Manuscript";
    public string Genre { get; set; } = "Fiction";
    public bool IsNonFiction { get; set; }
    public List<BookSceneNode> Nodes { get; set; } = [];
    public List<StoryEntity> Entities { get; set; } = [];
    public List<StoryRelation> Relations { get; set; } = [];
    public List<PlotBeat> PlotBeats { get; set; } = [];
    public WritingGoalSettings Goals { get; set; } = new();
    public BookCompileSettings Compile { get; set; } = new();

    public IEnumerable<BookSceneNode> ActiveManuscriptNodes =>
        Nodes.Where(n => !n.IsTrashed && n.Kind is BookNodeKind.Chapter or BookNodeKind.Scene or BookNodeKind.FrontMatter or BookNodeKind.BackMatter);

    public IEnumerable<BookSceneNode> ActiveScenes =>
        Nodes.Where(n => !n.IsTrashed && n.Kind is BookNodeKind.Scene or BookNodeKind.FrontMatter or BookNodeKind.BackMatter);

    public int TotalManuscriptWords => ActiveScenes.Sum(s => s.WordCount);

    public int GetNodeDisplayWords(BookSceneNode node)
    {
        if (node.Kind != BookNodeKind.Chapter)
            return node.WordCount;
        var sum = node.WordCount;
        foreach (var child in Nodes.Where(n => !n.IsTrashed && n.Kind == BookNodeKind.Scene && string.Equals(n.ParentId, node.Id, StringComparison.Ordinal)))
            sum += child.WordCount;
        return sum;
    }

    public BookSceneNode? FindContainingChapter(BookSceneNode? node)
    {
        if (node is null) return null;
        if (node.Kind == BookNodeKind.Chapter) return node;
        if (!string.IsNullOrEmpty(node.ParentId))
            return Nodes.FirstOrDefault(n => !n.IsTrashed && n.Kind == BookNodeKind.Chapter && string.Equals(n.Id, node.ParentId, StringComparison.Ordinal));
        return null;
    }

    public List<BookSceneNode> GetChapterScenes(BookSceneNode chapter)
    {
        var byParent = Nodes.Where(n => !n.IsTrashed && n.Kind == BookNodeKind.Scene && string.Equals(n.ParentId, chapter.Id, StringComparison.Ordinal)).ToList();
        if (byParent.Count > 0) return byParent;
        // Fallback: scenes following this chapter until the next chapter
        var result = new List<BookSceneNode>();
        var idx = Nodes.IndexOf(chapter);
        if (idx < 0) return result;
        for (var i = idx + 1; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            if (n.IsTrashed) continue;
            if (n.Kind == BookNodeKind.Chapter) break;
            if (n.Kind == BookNodeKind.Scene) result.Add(n);
        }
        return result;
    }

    public bool DeleteSnapshot(string sceneId, string snapshotId)
    {
        var scene = Nodes.FirstOrDefault(n => string.Equals(n.Id, sceneId, StringComparison.Ordinal));
        if (scene is null) return false;
        return scene.Snapshots.RemoveAll(s => string.Equals(s.Id, snapshotId, StringComparison.Ordinal)) > 0;
    }

    public BookSnapshot? TakeSnapshot(string sceneId, string? title = null)
    {
        var scene = Nodes.FirstOrDefault(n => string.Equals(n.Id, sceneId, StringComparison.Ordinal));
        if (scene is null) return null;
        var snap = new BookSnapshot(
            Guid.NewGuid().ToString("N")[..8],
            string.IsNullOrWhiteSpace(title) ? $"Snapshot #{scene.Snapshots.Count + 1}" : title.Trim(),
            DateTimeOffset.UtcNow,
            scene.Content,
            scene.WordCount);
        scene.Snapshots.Insert(0, snap);
        return snap;
    }

    public bool RestoreSnapshot(string sceneId, string snapshotId)
    {
        var scene = Nodes.FirstOrDefault(n => string.Equals(n.Id, sceneId, StringComparison.Ordinal));
        var snap = scene?.Snapshots.FirstOrDefault(s => string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (scene is null || snap is null) return false;
        TakeSnapshot(sceneId, "Auto-Backup Before Restore");
        scene.Content = snap.Content;
        return true;
    }

    public IReadOnlyList<SnapshotDiffLine> CompareSnapshotWithCurrent(string sceneId, string snapshotId)
    {
        var scene = Nodes.FirstOrDefault(n => string.Equals(n.Id, sceneId, StringComparison.Ordinal));
        var snap = scene?.Snapshots.FirstOrDefault(s => string.Equals(s.Id, snapshotId, StringComparison.Ordinal));
        if (scene is null || snap is null) return [];

        var oldParas = (snap.Content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var newParas = (scene.Content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var max = Math.Max(oldParas.Length, newParas.Length);
        var rows = new List<SnapshotDiffLine>(max);
        for (var i = 0; i < max; i++)
        {
            var a = i < oldParas.Length ? oldParas[i] : string.Empty;
            var b = i < newParas.Length ? newParas[i] : string.Empty;
            if (string.Equals(a, b, StringComparison.Ordinal))
                rows.Add(new SnapshotDiffLine("Same", a, b));
            else if (string.IsNullOrEmpty(a))
                rows.Add(new SnapshotDiffLine("Added", string.Empty, b));
            else if (string.IsNullOrEmpty(b))
                rows.Add(new SnapshotDiffLine("Removed", a, string.Empty));
            else
                rows.Add(new SnapshotDiffLine("Changed", a, b));
        }
        return rows;
    }

    public IReadOnlyList<CharacterMatrixRow> BuildCharacterAppearanceMatrix()
    {
        var scenes = ActiveScenes.ToList();
        var chars = Entities.Where(e => e.Kind == StoryEntityKind.Character).ToList();
        var result = new List<CharacterMatrixRow>(chars.Count);
        foreach (var ch in chars)
        {
            var mentionsByScene = FindEntityMentions(ch).ToDictionary(m => m.SceneId, m => m.Count, StringComparer.Ordinal);
            var cells = new List<CharacterMatrixCell>(scenes.Count);
            var total = 0;
            foreach (var sc in scenes)
            {
                var hits = mentionsByScene.GetValueOrDefault(sc.Id, 0);
                var isPov = !string.IsNullOrWhiteSpace(sc.PovCharacter) &&
                            (sc.PovCharacter.Contains(ch.Name, StringComparison.OrdinalIgnoreCase) ||
                             ch.Name.Contains(sc.PovCharacter.Trim(), StringComparison.OrdinalIgnoreCase));
                if (hits > 0 || isPov) total++;
                cells.Add(new CharacterMatrixCell(sc.Id, sc.Title, hits, isPov));
            }
            result.Add(new CharacterMatrixRow(ch.Id, ch.Name, total, cells));
        }
        return result;
    }

    public bool DeleteEntity(string entityId)
    {
        var removed = Entities.RemoveAll(e => string.Equals(e.Id, entityId, StringComparison.Ordinal)) > 0;
        if (removed)
            Relations.RemoveAll(r => string.Equals(r.SourceEntityId, entityId, StringComparison.Ordinal) || string.Equals(r.TargetEntityId, entityId, StringComparison.Ordinal));
        return removed;
    }

    public bool DeleteRelation(string relationId) =>
        Relations.RemoveAll(r => string.Equals(r.Id, relationId, StringComparison.Ordinal)) > 0;

    public bool DeletePlotBeat(string beatId) =>
        PlotBeats.RemoveAll(b => string.Equals(b.Id, beatId, StringComparison.Ordinal)) > 0;

    public bool RemoveResearchLink(string linkId) =>
        Nodes.RemoveAll(n => n.Kind == BookNodeKind.ResearchLink && string.Equals(n.Id, linkId, StringComparison.Ordinal)) > 0;

    public int EmptyTrash() => Nodes.RemoveAll(n => n.IsTrashed);

    public IReadOnlyList<ManuscriptSearchHit> SearchManuscript(string query, bool matchCase = false)
    {
        var hits = new List<ManuscriptSearchHit>();
        if (string.IsNullOrWhiteSpace(query)) return hits;
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        foreach (var scene in ActiveScenes)
        {
            var text = scene.Content ?? string.Empty;
            var pos = 0;
            while ((pos = text.IndexOf(query, pos, cmp)) >= 0)
            {
                var start = Math.Max(0, pos - 32);
                var end = Math.Min(text.Length, pos + query.Length + 44);
                var snippet = text[start..end].Replace("\r", "", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
                if (start > 0) snippet = "…" + snippet;
                if (end < text.Length) snippet += "…";
                hits.Add(new ManuscriptSearchHit(scene.Id, scene.Title, pos, query.Length, snippet));
                pos += Math.Max(1, query.Length);
                if (hits.Count >= 120) return hits;
            }
        }
        return hits;
    }

    public int ReplaceAllInManuscript(string query, string replacement, bool matchCase = false)
    {
        if (string.IsNullOrEmpty(query)) return 0;
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var replaced = 0;
        foreach (var scene in ActiveScenes)
        {
            if (string.IsNullOrEmpty(scene.Content)) continue;
            var text = scene.Content;
            var idx = text.IndexOf(query, 0, cmp);
            if (idx < 0) continue;
            var sb = new System.Text.StringBuilder(text.Length);
            var last = 0;
            while (idx >= 0)
            {
                sb.Append(text, last, idx - last);
                sb.Append(replacement);
                replaced++;
                last = idx + query.Length;
                idx = text.IndexOf(query, last, cmp);
            }
            sb.Append(text, last, text.Length - last);
            scene.Content = sb.ToString();
        }
        return replaced;
    }

    public bool MoveNode(string nodeId, bool moveUp)
    {
        var idx = Nodes.FindIndex(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
        if (idx < 0) return false;
        var target = moveUp ? idx - 1 : idx + 1;
        if (target < 0 || target >= Nodes.Count) return false;
        (Nodes[idx], Nodes[target]) = (Nodes[target], Nodes[idx]);
        // Re-derive scene ParentId from the nearest preceding non-trashed Chapter so hierarchy stays valid
        string? curChapId = null;
        foreach (var n in Nodes)
        {
            if (n.IsTrashed) continue;
            if (n.Kind == BookNodeKind.Chapter) curChapId = n.Id;
            else if (n.Kind == BookNodeKind.Scene && curChapId is not null) n.ParentId = curChapId;
        }
        return true;
    }

    public bool TrashNode(string nodeId)
    {
        var node = Nodes.FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
        if (node is null) return false;
        node.IsTrashed = true;
        if (node.Kind == BookNodeKind.Chapter)
        {
            foreach (var child in Nodes.Where(n => string.Equals(n.ParentId, node.Id, StringComparison.Ordinal)))
                child.IsTrashed = true;
        }
        return true;
    }

    public bool RestoreFromTrash(string nodeId)
    {
        var node = Nodes.FirstOrDefault(n => string.Equals(n.Id, nodeId, StringComparison.Ordinal));
        if (node is null) return false;
        node.IsTrashed = false;
        if (node.Kind == BookNodeKind.Chapter)
        {
            foreach (var child in Nodes.Where(n => string.Equals(n.ParentId, node.Id, StringComparison.Ordinal)))
                child.IsTrashed = false;
        }
        else if (!string.IsNullOrEmpty(node.ParentId))
        {
            var parent = Nodes.FirstOrDefault(n => string.Equals(n.Id, node.ParentId, StringComparison.Ordinal));
            if (parent is not null) parent.IsTrashed = false;
        }
        return true;
    }

    public IReadOnlyList<EntityMention> FindEntityMentions(StoryEntity entity)
    {
        var terms = new List<string> { entity.Name.Trim() };
        if (!string.IsNullOrWhiteSpace(entity.Aliases))
        {
            foreach (var alias in entity.Aliases.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (alias.Length >= 2) terms.Add(alias);
        }

        var results = new List<EntityMention>();
        foreach (var scene in ActiveScenes)
        {
            if (string.IsNullOrWhiteSpace(scene.Content)) continue;
            var hits = 0;
            foreach (var term in terms)
            {
                if (term.Length < 2) continue;
                var idx = 0;
                while ((idx = scene.Content.IndexOf(term, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
                {
                    hits++;
                    idx += term.Length;
                }
            }
            if (hits > 0) results.Add(new EntityMention(scene.Id, scene.Title, hits));
        }
        return results;
    }

    public IReadOnlyList<TimelineWarning> DetectTimelineConflicts()
    {
        var warnings = new List<TimelineWarning>();
        DateOnly? lastDate = null;
        string? lastTitle = null;

        foreach (var scene in ActiveScenes)
        {
            if (string.IsNullOrWhiteSpace(scene.StoryDate)) continue;
            if (DateOnly.TryParse(scene.StoryDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                if (lastDate.HasValue && parsed < lastDate.Value)
                {
                    warnings.Add(new TimelineWarning(
                        scene.Id,
                        scene.Title,
                        scene.StoryDate,
                        $"Occurs on {parsed:yyyy-MM-dd}, which is earlier than previous scene '{lastTitle}' ({lastDate.Value:yyyy-MM-dd})."));
                }
                lastDate = parsed;
                lastTitle = scene.Title;
            }
        }
        return warnings;
    }

    public void ApplyBeatTemplate(string templateName)
    {
        PlotBeats.Clear();
        (string Plotline, int Ch, string Title, string Desc, string Color)[] beats = templateName switch
        {
            "Save the Cat (15 Beats)" =>
            [
                ("Main Plot", 1, "Opening Image", "Snapshot of the protagonist's flawed world before change.", "#6366F1"),
                ("Main Plot", 1, "Theme Stated", "Someone hints at the central truth the hero must learn.", "#6366F1"),
                ("Main Plot", 1, "Set-Up", "Introduce stakes, allies, flaws, and what needs fixing.", "#3B82F6"),
                ("Main Plot", 2, "Catalyst", "Inciting incident shatters the status quo.", "#EF4444"),
                ("Main Plot", 2, "Debate", "Protagonist resists or weighs the cost of the leap.", "#F59E0B"),
                ("Main Plot", 3, "Break into Two", "Protagonist crosses the threshold into the new world.", "#10B981"),
                ("B-Story", 4, "B-Story", "Secondary relationship or thematic mirror enters.", "#F59E0B"),
                ("Main Plot", 5, "Fun & Games", "Promise of the premise — core genre set pieces.", "#6366F1"),
                ("Main Plot", 6, "Midpoint", "False victory or false defeat raises the stakes permanently.", "#EF4444"),
                ("Antagonist", 7, "Bad Guys Close In", "External pressure and internal flaws tighten.", "#EC4899"),
                ("Main Plot", 8, "All Is Lost", "Lowest moment; the old strategy completely fails.", "#EF4444"),
                ("Main Plot", 8, "Dark Night of the Soul", "Protagonist faces despair and uncovers inner truth.", "#8B5CF6"),
                ("Main Plot", 9, "Break into Three", "Synthesis of A-story and B-story reveals the true path.", "#10B981"),
                ("Main Plot", 10, "Finale", "Protagonist executes the new plan and defeats the antagonist.", "#2DD4BF"),
                ("Main Plot", 10, "Final Image", "Mirror of Opening Image proving lasting transformation.", "#2DD4BF")
            ],
            "Hero's Journey (12 Stages)" =>
            [
                ("Hero Arc", 1, "Ordinary World", "Establish hero's baseline life and hidden lack.", "#6366F1"),
                ("Hero Arc", 2, "Call to Adventure", "Disruption demands action.", "#EF4444"),
                ("Hero Arc", 2, "Refusal of the Call", "Fear or obligation makes the hero hesitate.", "#F59E0B"),
                ("Hero Arc", 3, "Meeting the Mentor", "Tools, wisdom, or courage acquired.", "#F59E0B"),
                ("Hero Arc", 4, "Crossing the Threshold", "Commitment to the unfamiliar realm.", "#10B981"),
                ("Trials", 5, "Tests, Allies, Enemies", "Learn the rules of the special world.", "#3B82F6"),
                ("Trials", 6, "Approach to Inmost Cave", "Prepare to enter the most dangerous place.", "#8B5CF6"),
                ("Hero Arc", 7, "The Ordeal", "Confront greatest fear and face symbolic death.", "#EF4444"),
                ("Hero Arc", 8, "Reward (Seizing the Sword)", "Hero claims the prize but danger lingers.", "#10B981"),
                ("Hero Arc", 9, "The Road Back", "Pursuit and consequences of seizing the prize.", "#EC4899"),
                ("Hero Arc", 10, "Resurrection", "Final climactic test purifying the hero.", "#EF4444"),
                ("Hero Arc", 10, "Return with the Elixir", "Hero returns transformed with a gift for the world.", "#2DD4BF")
            ],
            "Non-Fiction Book Blueprint" =>
            [
                ("Thesis", 1, "The Hook & Core Problem", "Why the status quo fails and why it matters right now.", "#6366F1"),
                ("Thesis", 2, "The Big Idea", "State the central framework or contrarian claim clearly.", "#2DD4BF"),
                ("Evidence", 3, "Case Study & Data", "Empirical proof, historical precedent, or field research.", "#10B981"),
                ("Counter", 4, "Steelman Counter-Arguments", "Address strongest objections honestly and decisively.", "#F59E0B"),
                ("Playbook", 5, "Step-by-Step Methodology", "Actionable system readers can apply immediately.", "#3B82F6"),
                ("Playbook", 6, "Future Outlook & Call to Action", "Synthesize lessons and leave a lasting mental model.", "#EC4899")
            ],
            _ => // Three-Act Structure
            [
                ("Act I · Setup", 1, "Hook & Inciting Incident", "Introduce protagonist, world, and disruptive event.", "#6366F1"),
                ("Act I · Setup", 2, "Plot Point 1", "Point of no return launching Act II.", "#10B981"),
                ("Act II · Confrontation", 3, "Rising Complications", "Hero pursues goal against escalating resistance.", "#3B82F6"),
                ("Act II · Confrontation", 4, "Midpoint Twist", "Major revelation shifts hero from reactive to proactive.", "#F59E0B"),
                ("Act II · Confrontation", 5, "Dark Night of the Soul", "Crisis forcing a fundamental internal choice.", "#EF4444"),
                ("Act III · Resolution", 6, "Climax & Resolution", "Decisive confrontation and new equilibrium.", "#2DD4BF")
            ]
        };

        foreach (var (pl, ch, title, desc, color) in beats)
            PlotBeats.Add(new PlotBeat { Plotline = pl, ChapterIndex = ch, Title = title, Description = desc, ColorHex = color });
    }

    public static BookProject CreateFromWriterDocument(WriterDocumentModel doc)
    {
        var book = new BookProject
        {
            Title = string.IsNullOrWhiteSpace(doc.Title) ? "Untitled Manuscript" : doc.Title,
            Compile = new BookCompileSettings { AuthorName = Environment.UserName }
        };

        BookSceneNode? currentChapter = null;
        var currentBody = new List<string>();
        var currentSceneTitle = "Opening Scene";

        void FlushScene()
        {
            if (currentBody.Count == 0) return;
            if (currentChapter is null)
            {
                currentChapter = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = "Chapter 1" };
                book.Nodes.Add(currentChapter);
            }
            book.Nodes.Add(new BookSceneNode
            {
                ParentId = currentChapter.Id,
                Kind = BookNodeKind.Scene,
                Title = currentSceneTitle,
                Content = string.Join("\n\n", currentBody),
                Synopsis = currentBody[0].Length > 120 ? currentBody[0][..120] + "…" : currentBody[0]
            });
            currentBody.Clear();
        }

        foreach (var b in doc.Blocks)
        {
            if (b.Kind == WriterBlockKind.Title && !string.IsNullOrWhiteSpace(b.Text))
            {
                book.Title = b.Text.Trim();
            }
            else if (b.Kind == WriterBlockKind.Heading1)
            {
                FlushScene();
                currentChapter = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = string.IsNullOrWhiteSpace(b.Text) ? "Chapter" : b.Text.Trim() };
                book.Nodes.Add(currentChapter);
                currentSceneTitle = currentChapter.Title + " — Scene 1";
            }
            else if (b.Kind == WriterBlockKind.Heading2)
            {
                FlushScene();
                currentSceneTitle = string.IsNullOrWhiteSpace(b.Text) ? "Scene" : b.Text.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(b.Text))
            {
                currentBody.Add(b.Text.Trim());
            }
        }
        FlushScene();

        if (book.Nodes.Count == 0)
        {
            var ch = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = "Chapter 1" };
            book.Nodes.Add(ch);
            book.Nodes.Add(new BookSceneNode { ParentId = ch.Id, Kind = BookNodeKind.Scene, Title = "Scene 1", Content = "" });
        }

        book.ApplyBeatTemplate("Three-Act Structure");
        return book;
    }

    public void SyncFromWriterDocument(WriterDocumentModel source)
    {
        var parsed = CreateFromWriterDocument(source);
        Title = parsed.Title;
        var existingMetaByTitle = Nodes
            .Where(n => !n.IsTrashed && n.Kind != BookNodeKind.ResearchLink)
            .GroupBy(n => n.Title.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var researchAndTrash = Nodes.Where(n => n.IsTrashed || n.Kind == BookNodeKind.ResearchLink).ToList();
        var merged = new List<BookSceneNode>();
        foreach (var node in parsed.Nodes)
        {
            if (existingMetaByTitle.TryGetValue(node.Title.Trim(), out var prev))
            {
                node.Synopsis = prev.Synopsis;
                node.Status = prev.Status;
                node.LabelColorHex = prev.LabelColorHex;
                node.PovCharacter = prev.PovCharacter;
                node.Location = prev.Location;
                node.StoryDate = prev.StoryDate;
                node.TargetWords = prev.TargetWords;
                node.Notes = prev.Notes;
                node.Snapshots = prev.Snapshots;
            }
            merged.Add(node);
        }
        merged.AddRange(researchAndTrash);
        Nodes = merged;
    }

    public void SyncToWriterDocument(WriterDocumentModel target)
    {
        target.Title = Title;
        target.Blocks.Clear();
        target.Blocks.Add(WriterBlock.Create(WriterBlockKind.Title, Title));
        if (!string.IsNullOrWhiteSpace(Compile.Subtitle))
            target.Blocks.Add(WriterBlock.Create(WriterBlockKind.Subtitle, Compile.Subtitle));

        foreach (var node in ActiveManuscriptNodes)
        {
            if (node.Kind == BookNodeKind.Chapter)
            {
                target.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading1, node.Title));
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(node.Title))
                    target.Blocks.Add(WriterBlock.Create(WriterBlockKind.Heading2, node.Title));
                foreach (var para in (node.Content ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = para.Trim();
                    if (!string.IsNullOrEmpty(trimmed))
                        target.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, trimmed));
                }
            }
        }
        if (target.Blocks.Count == 0)
            target.Blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, string.Empty));
    }

    public static BookProject CreateSampleNovel()
    {
        var book = new BookProject
        {
            Title = "The Glass Meridian",
            Genre = "Literary Sci-Fi Thriller",
            Compile = new BookCompileSettings
            {
                AuthorName = "Elena Vance",
                Subtitle = "Book One of the Meridian Chronicles",
                Publisher = "Folio Press",
                Dedication = "For every writer who builds whole worlds one quiet morning at a time.",
                ThemeName = "Classic Literary",
                TrimSize = "6x9",
                UseDropCaps = true
            }
        };

        var ch1 = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = "Chapter 1 · The Clockwork Harbor", LabelColorHex = "#6366F1" };
        var s1 = new BookSceneNode
        {
            ParentId = ch1.Id,
            Kind = BookNodeKind.Scene,
            Title = "Fog Over Dock Nine",
            Synopsis = "Cartographer Mara Lin intercepts an encrypted tide chart that shouldn't exist on any imperial register.",
            Status = SceneStatus.Revised,
            LabelColorHex = "#2DD4BF",
            PovCharacter = "Mara Lin",
            Location = "Clockwork Harbor",
            StoryDate = "2089-10-14",
            TargetWords = 1200,
            Notes = "Establish the brass foghorns and Mara's habit of checking her pocket compass.",
            Content = """
                Rain hammered the iron awning of Dock Nine, drumming a restless cadence against the salt-stained glass. Mara Lin turned the brass astrolabe in her gloved fingers and watched the ferry lights vanish into the silver harbor fog.

                "You're late," Julian Mercer said from the shadow of the crane gantry. He held up a waxed oilskin tube. "And the harbor master already asked twice why a senior cartographer is loitering near the quarantine slip."

                "I wasn't loitering," Mara replied quietly. "I was waiting for a tide that isn't printed on any Admiralty chart."

                Julian hesitated, then slid the cylinder across the wet crate between them. Inside lay a single sheet of translucent vellum etched with meridian lines that curved inward—toward an island no satellite had ever photographed.
                """
        };
        var s2 = new BookSceneNode
        {
            ParentId = ch1.Id,
            Kind = BookNodeKind.Scene,
            Title = "The Cartographer's Vault",
            Synopsis = "Mara decodes the watermark inside the Archive tower and realizes her mentor hid the key.",
            Status = SceneStatus.FirstDraft,
            LabelColorHex = "#6366F1",
            PovCharacter = "Mara Lin",
            Location = "Meridian Archive",
            StoryDate = "2089-10-15",
            TargetWords = 1500,
            Content = """
                High above the harbor, the Meridian Archive smelled of ozone, cedar, and centuries of folded linen. Mara spread the stolen vellum across the backlit drafting table and switched on the ultraviolet lamp.

                Faint cobalt numerals bloomed along the margin. They were written in Professor Orlov's unmistakable cramped hand—the exact cipher he had taught her before he vanished three winters ago. The coordinates pointed forty leagues south of the Glass Meridian, where compasses spun like trapped moths.
                """
        };

        var ch2 = new BookSceneNode { Kind = BookNodeKind.Chapter, Title = "Chapter 2 · Crossing the Line", LabelColorHex = "#F59E0B" };
        var s3 = new BookSceneNode
        {
            ParentId = ch2.Id,
            Kind = BookNodeKind.Scene,
            Title = "Departure of the Albatross",
            Synopsis = "Mara and Julian charter a survey cutter before Directorate agents lock down the docks.",
            Status = SceneStatus.Outline,
            LabelColorHex = "#F59E0B",
            PovCharacter = "Julian Mercer",
            Location = "Survey Cutter Albatross",
            StoryDate = "2089-10-16",
            TargetWords = 1800,
            Content = """
                By dawn, two Directorate cutters were already idling outside the breakwater. Julian checked the fuel gauges twice while Mara lashed the brass instruments to the chartroom bulkhead.

                "Once we clear the lighthouse," Julian muttered, "there is no polite way to explain this to the Admiralty."

                "Good," Mara said, easing the throttle forward. "Polite maps never found anything worth keeping."
                """
        };

        book.Nodes.AddRange([ch1, s1, s2, ch2, s3]);
        book.TakeSnapshot(s1.Id, "Draft 1 — Before Harbor Revision");

        var mara = new StoryEntity { Kind = StoryEntityKind.Character, Name = "Mara Lin", Aliases = "Mara", Role = "Protagonist · Senior Cartographer", Summary = "Methodical hydrographer hunting the truth behind her vanished mentor.", Traits = "Observant, stubborn, carries a brass astrolabe", ArcNotes = "Learns to trust instinct over institutional certainty.", ColorHex = "#2DD4BF" };
        var julian = new StoryEntity { Kind = StoryEntityKind.Character, Name = "Julian Mercer", Aliases = "Julian", Role = "Ally · Smuggler & Pilot", Summary = "Former naval navigator who knows every blind spot in the harbor radar.", Traits = "Dry wit, pragmatic, fiercely loyal", ArcNotes = "Moves from reluctant hired hand to true partner.", ColorHex = "#6366F1" };
        var orlov = new StoryEntity { Kind = StoryEntityKind.Character, Name = "Professor Orlov", Aliases = "Orlov", Role = "Missing Mentor", Summary = "Archivist who discovered the anomaly along the Glass Meridian.", Traits = "Cryptic, meticulous cipher-maker", ColorHex = "#F59E0B" };
        var harbor = new StoryEntity { Kind = StoryEntityKind.Location, Name = "Clockwork Harbor", Aliases = "Dock Nine", Role = "Primary Setting", Summary = "Fog-shrouded tidal port powered by brass tide-locks and crane gantries.", ColorHex = "#3B82F6" };
        var archive = new StoryEntity { Kind = StoryEntityKind.Location, Name = "Meridian Archive", Aliases = "Archive", Role = "Cartographic Vault", Summary = "High stone tower housing three centuries of maritime charts.", ColorHex = "#A855F7" };

        book.Entities.AddRange([mara, julian, orlov, harbor, archive]);
        book.Relations.AddRange(
        [
            new StoryRelation("r1", mara.Id, julian.Id, "Reluctant Ally"),
            new StoryRelation("r2", orlov.Id, mara.Id, "Mentor"),
            new StoryRelation("r3", mara.Id, archive.Id, "Works At"),
            new StoryRelation("r4", julian.Id, harbor.Id, "Operates In")
        ]);

        book.ApplyBeatTemplate("Save the Cat (15 Beats)");
        book.Goals.DailyWordLog[DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = 1620;
        book.Goals.DailyWordLog[DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = 1840;
        book.Goals.DailyWordLog[DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] = book.TotalManuscriptWords;
        return book;
    }
}
