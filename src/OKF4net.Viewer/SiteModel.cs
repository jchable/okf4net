// SPDX-License-Identifier: LGPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using OKF4net.Internal;
using OKF4net.Providers;
using OKF4net.Yaml;

namespace OKF4net.Viewer;

/// <summary>
/// Projects a loaded <see cref="Bundle"/> into the display model the viewer
/// renders. The asynchronous projection can fetch evicted concept bodies.
/// </summary>
public static class SiteModel
{
    internal const string ImageDirectory = "~okf-images";

    /// <summary>Maximum distinct image bytes copied to one generated site (32 MiB).</summary>
    internal const int MaxCopiedAssetBytes = 32 * 1024 * 1024;

    /// <summary>Maximum bytes copied for an individual image (8 MiB).</summary>
    internal const int MaxCopiedAssetFileBytes = 8 * 1024 * 1024;

    /// <summary>
    /// The href of <paramref name="to"/>'s generated page, relative to
    /// <paramref name="from"/>'s. Always <c>/</c>-separated and suffixed
    /// <c>.html</c>, with each segment URI-encoded, so the generated site is navigable straight off the
    /// filesystem (<c>file://</c>) at any nesting depth.
    /// </summary>
    /// <param name="from">The concept whose page contains the link.</param>
    /// <param name="to">The concept being linked to.</param>
    public static string RelativeHref(ConceptId from, ConceptId to)
    {
        // Only the directory part of `from` matters: a page at a/b/c.html
        // sits in directory a/b, so it is 2 levels deep.
        var fromDir = from.Segments;
        var toPath = to.Segments;

        var common = 0;
        while (common < fromDir.Count - 1
               && common < toPath.Count - 1
               && string.Equals(fromDir[common], toPath[common], StringComparison.Ordinal))
        {
            common++;
        }

        var up = Enumerable.Repeat("..", fromDir.Count - 1 - common);
        var down = PageSegments(to).Skip(common);
        return OkfPathResolver.EncodePath(string.Join('/', up.Concat(down)));
    }

    /// <summary>
    /// Projects <paramref name="bundle"/> into the viewer's display model.
    /// Loading is permissive upstream, so a bundle carrying parse errors
    /// still yields a site -- the errors travel in
    /// <see cref="ViewerSite.ParseErrors"/> rather than aborting.
    /// </summary>
    /// <param name="bundle">The loaded bundle to project.</param>
    /// <exception cref="InvalidOperationException">The bundle has evictable bodies. Use <see cref="BuildAsync"/>.</exception>
    public static ViewerSite Build(Bundle bundle) => Build(bundle, MaxSiteDisplayChars);

    /// <summary>Projects the loaded bundle, reading each evicted body at its loaded version.</summary>
    /// <exception cref="BundleVersionMismatchException">A required body changed or disappeared.</exception>
    public static ValueTask<ViewerSite> BuildAsync(Bundle bundle, CancellationToken ct = default) =>
        BuildCoreAsync(bundle, MaxSiteDisplayChars, ct);

    /// <summary><see cref="Build(Bundle)"/> with the site's display limit as a parameter, so tests can reach it cheaply.</summary>
    internal static ViewerSite Build(Bundle bundle, int siteDisplayChars)
    {
        if (bundle.UsesEvictableBodies)
        {
            throw new InvalidOperationException("The concept body is not resident. Use BuildAsync.");
        }

        return SyncBridge.RunCancellable(ct => BuildCoreAsync(bundle, siteDisplayChars, ct));
    }

    private static async ValueTask<ViewerSite> BuildCoreAsync(Bundle bundle, int siteDisplayChars, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // The index first: the page head reads the trust tier and the stale
        // date from it and never re-derives them (spec §11.3, C5).
        var index = SiteIndex.Build(bundle);
        var indexed = new Dictionary<string, IndexConcept>(StringComparer.Ordinal);
        foreach (var concept in index.Concepts)
        {
            indexed[concept.Id.ToString()] = concept;
        }

        var concepts = bundle.Concepts;
        var pages = new List<ViewerPage>(concepts.Count);
        var entries = new List<IndexEntry>(concepts.Count);
        var budget = new DisplayBudget(siteDisplayChars);

        foreach (var concept in concepts)
        {
            // IndexGenerator groups an empty `type` under "Other" and expects
            // a non-null description.
            var frontmatter = concept.Document.StoredFrontmatter;
            var body = await concept.Document.GetBodyAsync(ct).ConfigureAwait(false);
            var page = BuildPage(bundle, concept, indexed[concept.Id.ToString()], budget, body);
            pages.Add(page);
            entries.Add(new IndexEntry(
                Type: frontmatter.Type ?? string.Empty,
                Title: page.Title,
                Link: OkfPathResolver.EncodePath(page.RelativeHtmlPath),
                Description: frontmatter.Description ?? string.Empty));
        }

        // The location and the §8 display path of each problem (spec §9, Viewer row): the
        // same strings the path-based members projected, so the generated HTML does not change.
        return new ViewerSite(
            bundle.Location,
            new SnapshotList<ViewerPage>(pages),
            IndexGenerator.BuildIndexText(entries),
            new SnapshotList<ViewerParseError>(bundle.ParseProblems.Select(p => new ViewerParseError(bundle.DisplayPath(p), p.Error)).ToList()))
        {
            Index = index,
            BundleName = BundleNameOf(bundle.Location),
            GraphPagePath = FreeGraphPagePath(pages),
            SourceBundle = bundle,
        };
    }

    private static ViewerPage BuildPage(Bundle bundle, Concept concept, IndexConcept indexed, DisplayBudget budget, string body)
    {
        var frontmatter = concept.Document.StoredFrontmatter;

        var title = DisplayTitle(concept);

        var links = bundle.LinksFrom(concept.Id)
            .Where(l => l.Field is null && (l.GraphTarget is not null || l.TargetIsNonConceptFile))
            .Select(l => new ViewerLink(l.Raw, l.Target is { } target ? RelativeHref(concept.Id, target) + FragmentOf(l.Raw) : string.Empty, l.Exists)
            {
                TargetIsNonConceptFile = l.TargetIsNonConceptFile,
            })
            .ToList();

        var backlinks = bundle.Backlinks(concept.Id)
            .Select(source => new ViewerLink(
                source.ToString(),
                RelativeHref(concept.Id, source),
                Exists: true))
            .ToList();

        var displayBody = StripDuplicateTitle(body, title);
        return new ViewerPage(
            concept.Id,
            title,
            PagePath(concept.Id),
            new SnapshotList<ViewerFrontmatterEntry>(FrontmatterEntries(frontmatter, budget)),
            body,
            new SnapshotList<ViewerLink>(links),
            new SnapshotList<ViewerLink>(backlinks))
        {
            DisplayBody = displayBody,
            Head = BuildHead(frontmatter, indexed),
            ImageTargets = ResolveImages(bundle, concept.Key ?? concept.Id.ToKey(), displayBody),
        };
    }

    private static IReadOnlyDictionary<string, PathResolution> ResolveImages(Bundle bundle, BundleKey fileKey, string body)
    {
        var images = new Dictionary<string, PathResolution>(StringComparer.Ordinal);
        foreach (var raw in LinkScanner.ExtractImageTargets(body).Distinct(StringComparer.Ordinal))
        {
            var path = OkfPathResolver.Resolve(fileKey, raw, PathContext.Link);
            if (path.Kind == PathResolutionKind.Key && (path.Key is not { IsMarkdown: false } candidate
                || BundleNames.HasDotSegment(candidate.ToString()) || !bundle.IsKeyAllowed(candidate, out _)))
            {
                path = new(PathResolutionKind.Unresolvable);
            }

            images.TryAdd(raw, path);
        }

        return images.Count == 0 ? SnapshotDictionary<string, PathResolution>.Empty : new SnapshotDictionary<string, PathResolution>(images);
    }

    /// <summary>The display title: the frontmatter <c>title</c>, else the concept id.</summary>
    internal static string DisplayTitle(Concept concept)
    {
        var title = concept.Document.StoredFrontmatter.Title;
        return string.IsNullOrWhiteSpace(title) ? concept.Id.ToString() : title;
    }

    /// <summary>The generated page's filesystem path relative to the site root.</summary>
    internal static string PagePath(ConceptId id) => string.Join('/', PageSegments(id));

    private static readonly BundleKeyValidator PageNameValidator = new(
        BundleKeyConstraintSets.Windows | BundleKeyConstraints.WindowsReservedNames
        | BundleKeyConstraints.WellFormedUnicode | BundleKeyConstraints.RequireNfc, BundleKeyPolicy.Native);

    private static IEnumerable<string> PageSegments(ConceptId id)
    {
        for (var i = 0; i < id.Segments.Count; i++)
        {
            var segment = id.Segments[i];
            var extension = i == id.Segments.Count - 1 ? ".html" : string.Empty;
            var name = segment + extension;
            // Every page leaf ends in .html. Keep those names available for pages
            // at every depth, including the generated index and graph at the root.
            if (name[0] != '~'
                && (extension.Length != 0 || !name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
                && !(id.Segments[0].Equals("assets", StringComparison.OrdinalIgnoreCase)
                     && ViewerAssets.OutputFiles.Contains(string.Join('/', id.Segments.Take(i + 1)) + extension))
                && BundleKey.TryParse(name, out var key, out _)
                && key.Utf8ByteCount <= 255 && PageNameValidator.CheckKey(key) is null)
            {
                yield return name;
            }
            else
            {
                // Reserve '~' for names remapped to a bounded, portable component. Hash the
                // original code units so the result preserves distinctions between spellings.
                var bytes = MemoryMarshal.AsBytes(segment.AsSpan());
                yield return "~" + Convert.ToHexStringLower(SHA256.HashData(bytes)) + extension;
            }
        }
    }

    /// <summary>
    /// The <c>#fragment</c> suffix of a raw link target, including the
    /// <c>#</c>, or the empty string when the target carries none.
    ///
    /// <see cref="ConceptLink.Resolve"/> strips the fragment before decoding
    /// the ID. Re-attaching it here, onto the
    /// generated href, is what keeps a deep link such as
    /// <c>[usage](a/b.md#usage)</c> landing on <c>a/b.html#usage</c> instead
    /// of the top of the target page. Applied unconditionally, including for
    /// links to a missing concept: <c>viewer.js</c> only ever reads that
    /// entry's <c>href</c> when its <c>exists</c> flag is true, so a
    /// fragment tagging along on a broken link's (unused) href is inert, not
    /// "bogus" in any observable sense.
    /// </summary>
    private static string FragmentOf(string raw)
    {
        var idx = raw.IndexOf('#');
        return idx >= 0 ? raw[idx..] : string.Empty;
    }

    /// <summary>
    /// What a page shows in place of a frontmatter key or value the emitter refuses to write
    /// (a <see cref="YamlEmitException"/>), so one such value never stops the site from being
    /// built (ruling R21 d). A value read from a file reaches it through a tag only a
    /// <c>%TAG</c> directive can write: the reader already refuses what is nested too deep, and
    /// an emit that would pass the emitter's output bounds passes the display limit first
    /// (<see cref="PageLimitNote"/>).
    /// </summary>
    internal const string UnwritableValueNote = "(not shown: this value cannot be written as YAML)";

    /// <summary>
    /// What a page shows in place of a key or value whose text would take the page's structured
    /// frontmatter past <see cref="YamlEmitter.MaxDisplayChars"/> (ruling R31: a value nested deep
    /// is written with twice its depth in indentation per scalar, so 8 KB of YAML can make 6.9 MB).
    /// </summary>
    internal const string PageLimitNote = "(not shown: this value's text would pass the 4 MiB of frontmatter a page shows)";

    /// <summary>
    /// What a page shows in place of a key or value whose text would take the whole site's
    /// structured frontmatter past <see cref="MaxSiteDisplayChars"/> (ruling R36).
    /// </summary>
    internal const string SiteLimitNote = "(not shown: this value's text would pass the 64 MiB of frontmatter the site shows)";

    /// <summary>
    /// The most emitted frontmatter text a whole site shows, in characters: 64 MiB (ruling R36).
    /// Each page is limited to <see cref="YamlEmitter.MaxDisplayChars"/>, but a bundle has as many
    /// pages as concepts, and the site model holds every page before it is written: this bounds
    /// that text in memory and on disk (128 MB of UTF-16 at most).
    /// </summary>
    internal const int MaxSiteDisplayChars = 64 * 1024 * 1024;

    /// <summary>
    /// What is left of the page's and the site's display limits. One per site, its page part reset
    /// for each page (<see cref="StartPage"/>).
    /// </summary>
    private sealed class DisplayBudget(int site)
    {
        private int _page = YamlEmitter.MaxDisplayChars;
        private int _site = site;

        public void StartPage() => _page = YamlEmitter.MaxDisplayChars;

        /// <summary>
        /// Takes <paramref name="length"/> characters of text a page is about to show from both
        /// limits, before that text is built (a joined list, a scalar copied by aliases), and says
        /// whether they fit; otherwise nothing is taken and <paramref name="note"/> is the note that
        /// says why it is not shown.
        /// </summary>
        public bool Reserve(long length, out string note)
        {
            if (length > Math.Min(_page, _site))
            {
                note = _site < _page ? SiteLimitNote : PageLimitNote;
                return false;
            }

            _page -= (int)length;
            _site -= (int)length;
            note = "";
            return true;
        }

        /// <summary>
        /// <paramref name="value"/>'s compact YAML emission without its final line break, taken from
        /// both limits; otherwise the note that says why it is not shown.
        /// </summary>
        public (string Text, bool Shown) Emit(YamlValue value)
        {
            var limit = Math.Min(_page, _site);
            try
            {
                var text = YamlEmitter.EmitForDisplay(value, limit);
                _page -= text.Length;
                _site -= text.Length;
                return (text.TrimEnd('\n'), true);
            }
            catch (YamlEmitException e) when (e.Message.EndsWith(YamlEmitter.DisplaySizeExceededMessage, StringComparison.Ordinal))
            {
                return (_site < _page ? SiteLimitNote : PageLimitNote, false);
            }
            catch (YamlEmitException)
            {
                return (UnwritableValueNote, false);
            }
        }
    }

    /// <summary>
    /// A frontmatter value as one display string, and whether it is a
    /// structure (spec §11.3, C6). A scalar is shown as written (but for the budget below); a non-empty
    /// sequence of scalars is joined by <c>", "</c> (the mockup's
    /// <c>finance, margin, attested</c>); anything else keeps P1's compact YAML
    /// emission, line breaks kept (the cell shows it as pre-formatted text) --
    /// dropping it would silently hide <c>sources</c> and every structured
    /// producer key -- and is never truncated. A value the emitter refuses to
    /// write, or whose text would pass what is left of the page's or the
    /// site's <paramref name="budget"/>, is shown as the note that says which.
    /// </summary>
    private static (string Text, bool Structured) DisplayValue(YamlValue value, DisplayBudget budget)
    {
        // Every text built here is taken from the budget first: aliases copy a scalar for free, so a
        // small file can ask for far more text than it holds (a Codex review: 25 KB made 8 MB).
        if (value.AsDisplayString() is { } scalar)
        {
            return budget.Reserve(scalar.Length, out var scalarNote) ? (scalar, false) : (scalarNote, false);
        }

        if (value.AsSequence() is { Count: > 0 } items)
        {
            var parts = new List<string>(items.Count);
            long joined = 0;
            foreach (var item in items)
            {
                if (item.AsDisplayString() is not { } part)
                {
                    parts = null;
                    break;
                }

                parts.Add(part);
                joined += part.Length + 2;
            }

            if (parts is not null)
            {
                joined -= 2;   // the separators: one fewer than the items
                return budget.Reserve(joined, out var listNote) ? (string.Join(", ", parts), false) : (listNote, false);
            }
        }

        var (text, shown) = budget.Emit(value);
        return (text, shown && value is YamlSequence or YamlMapping);
    }

    /// <summary>The keys the title and the chips already show: never among the four unfolded entries (A27).</summary>
    private static readonly HashSet<string> ShownAbove = new(StringComparer.Ordinal) { "type", "title", "status", "verified", "stale_after" };

    /// <summary>How many entries the folded frontmatter box shows (A27).</summary>
    internal const int FoldedEntries = 4;

    private static List<ViewerFrontmatterEntry> FrontmatterEntries(Frontmatter frontmatter, DisplayBudget budget)
    {
        var entries = new List<ViewerFrontmatterEntry>();
        var unfolded = 0;
        budget.StartPage();
        foreach (var e in frontmatter.AsMapping().Entries)
        {
            var key = e.Key.AsDisplayString() is { } keyText
                ? (budget.Reserve(keyText.Length, out var keyNote) ? keyText : keyNote)
                : budget.Emit(e.Key).Text;
            var (text, structured) = DisplayValue(e.Value, budget);
            var extra = true;
            // Matched as YamlMapping.Get matches: an untagged string key only (`!x title` is not
            // the title), whatever the display text of the key.
            var shownAbove = e.Key is YamlString { Tag: null } plain && ShownAbove.Contains(plain.Value);
            if (!shownAbove && unfolded < FoldedEntries)
            {
                unfolded++;
                extra = false;
            }

            entries.Add(new ViewerFrontmatterEntry(key, text) { Structured = structured, Extra = extra });
        }

        return entries;
    }

    /// <summary>
    /// The chips' data (spec §11.3, C5). The tier and the stale date come from
    /// the index. OKF v0.3 §5.2–§5.4: the latest readable event is shown,
    /// preferring current events to history; unknown status retains its raw scalar.
    /// </summary>
    private static ViewerPageHead BuildHead(Frontmatter frontmatter, IndexConcept indexed)
    {
        var lifecycle = frontmatter.Lifecycle;
        var status = frontmatter.Get("status")?.AsDisplayString();
        if (lifecycle.Status == ConceptStatus.Unknown)
        {
            status = AuditVocabulary.Name(lifecycle.Status);
            if (lifecycle.StatusRaw is { } raw) { status += $" ({raw})"; }
        }
        else if (string.IsNullOrWhiteSpace(status))
        {
            status = null;
        }

        var current = frontmatter.CurrentVerified;
        var set = current.Count > 0 ? current : frontmatter.Verified;

        string? verifier = null;
        string? date = null;
        var latest = Trust.LatestEvent(set);
        if (latest is { } last)
        {
            var by = last.By!.Value;
            // Trimmed; an empty or whitespace-only verifier is absent, so the
            // chip never renders an empty segment. The tier (above) is untouched.
            verifier = (by.IsHuman && by.IsWellFormed ? by.Id! : by.Raw).Trim();
            if (verifier.Length == 0)
            {
                verifier = null;
            }

            date = DateOf(last.At);
        }

        return new ViewerPageHead(
            frontmatter.Type ?? string.Empty,
            status,
            indexed.Trust,
            verifier,
            date,
            latest is null ? 0 : Math.Max(0, set.Count - 1),
            indexed.StaleAfterDate)
        {
            StaleAfterMalformedText = indexed.StaleAfterMalformed ? AuditVocabulary.Freshness(lifecycle, false) : null,
        };
    }

    /// <summary>A verification date for display: <c>YYYY-MM-DD</c> when <paramref name="at"/> starts so, else as written; null when absent.</summary>
    private static string? DateOf(string? at)
    {
        if (string.IsNullOrEmpty(at))
        {
            return null;
        }

        if (at.Length >= 10)
        {
            var d = at.AsSpan(0, 10);
            var iso = d[4] == '-' && d[7] == '-'
                && char.IsAsciiDigit(d[0]) && char.IsAsciiDigit(d[1]) && char.IsAsciiDigit(d[2]) && char.IsAsciiDigit(d[3])
                && char.IsAsciiDigit(d[5]) && char.IsAsciiDigit(d[6]) && char.IsAsciiDigit(d[8]) && char.IsAsciiDigit(d[9]);
            if (iso)
            {
                return at[..10];
            }
        }

        return at;
    }

    /// <summary>
    /// <paramref name="body"/> without its first non-blank line when that line
    /// is a level-1 ATX heading at column 0 whose text equals
    /// <paramref name="title"/> (ordinal, after both are normalized), and
    /// without the blank lines before it (spec §11.3, C4). Lines are split by
    /// <see cref="LfLines"/> (a final <c>\r</c> stripped); a blank line is
    /// empty or made of spaces and tabs. The comparison is on raw text, never
    /// on rendered markup: a heading with inline markup is stripped only when
    /// the title is written with the same markup (<c>**T**</c> against
    /// <c># **T**</c>). Anything else -- setext, a heading inside a fence,
    /// another text -- is left alone: a kept duplicate costs nothing, a wrong
    /// removal would delete content.
    /// </summary>
    /// <param name="body">The raw markdown body.</param>
    /// <param name="title">The display title.</param>
    internal static string StripDuplicateTitle(string body, string title)
    {
        var wanted = NormalizeSpaces(title);
        foreach (var line in LfLines.SplitSpans(body))
        {
            var text = body.AsSpan(line.Start, line.ContentEnd - line.Start);
            if (IsBlank(text))
            {
                continue;
            }

            return AtxH1Text(text) is { } heading && string.Equals(NormalizeSpaces(heading), wanted, StringComparison.Ordinal)
                ? body[line.TerminatorEnd..]
                : body;
        }

        return body;
    }

    private static bool IsBlank(ReadOnlySpan<char> line)
    {
        foreach (var ch in line)
        {
            if (ch != ' ' && ch != '\t')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The text of a level-1 ATX heading at column 0 (<c>#</c> then a space or
    /// a tab, or <c>#</c> alone), or null. The closing sequence of <c>#</c> is
    /// removed only when a space or a tab precedes it or it is the whole
    /// content (CommonMark §4.2: <c># C#</c> keeps "C#").
    /// </summary>
    private static string? AtxH1Text(ReadOnlySpan<char> line)
    {
        if (line.Length == 0 || line[0] != '#')
        {
            return null;
        }

        if (line.Length > 1 && line[1] != ' ' && line[1] != '\t')
        {
            return null;
        }

        var content = line[1..].TrimEnd(" \t");
        var k = content.Length;
        while (k > 0 && content[k - 1] == '#')
        {
            k--;
        }

        if (k < content.Length && (k == 0 || content[k - 1] == ' ' || content[k - 1] == '\t'))
        {
            content = content[..k];
        }

        return content.ToString();
    }

    /// <summary>Spaces and tabs at the ends removed, inner runs of them collapsed to one space.</summary>
    private static string NormalizeSpaces(string text)
    {
        var sb = new StringBuilder(text.Length);
        var pending = false;
        foreach (var ch in text)
        {
            if (ch == ' ' || ch == '\t')
            {
                pending = sb.Length > 0;
                continue;
            }

            if (pending)
            {
                sb.Append(' ');
                pending = false;
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    /// <summary>The bundle's name: the root folder's name, <c>bundle</c> when it has none (spec §12.3).</summary>
    /// <param name="root">The bundle root, absolute or relative, with or without a trailing separator.</param>
    internal static string BundleNameOf(string root)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
        return string.IsNullOrEmpty(name) ? "bundle" : name;
    }

    /// <summary>
    /// The graph page's file name (spec §12.3, A25): the first of
    /// <c>graph.html</c>, <c>graph-1.html</c>, <c>graph-2.html</c>… equal,
    /// ignoring case, to none of: a page's path, <c>index.html</c>, the first
    /// segment of a page's path (a folder). Never a refusal to render.
    /// </summary>
    /// <param name="pages">The site's pages.</param>
    internal static string FreeGraphPagePath(IReadOnlyList<ViewerPage> pages)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index.html" };
        foreach (var page in pages)
        {
            taken.Add(page.RelativeHtmlPath);
            var slash = page.RelativeHtmlPath.IndexOf('/');
            if (slash > 0)
            {
                taken.Add(page.RelativeHtmlPath[..slash]);
            }
        }

        for (var n = 0; ; n++)
        {
            var name = n == 0 ? "graph.html" : $"graph-{n}.html";
            if (!taken.Contains(name))
            {
                return name;
            }
        }
    }
}
