// SPDX-License-Identifier: LGPL-3.0-or-later
using OKF4net.Yaml;

namespace OKF4net.Tests;

/// <summary>
/// The five warnings about how a frontmatter is written (OKF v0.3 §4, design
/// 2026-11-30 lot 2 §6.7): a number or a boolean where text is read, a tag
/// outside the core schema, a <c>&lt;&lt;</c> key, a <c>%YAML</c> directive of
/// another version and a first line that is <c>---</c> followed by blanks. Each
/// one is a warning: none changes the verdict.
/// </summary>
public class FrontmatterSyntaxDiagnosticsTests
{
    private const string Recommended = "type: Note\ndescription: D\nresource: https://x\n";

    private const string Complete = Recommended + "title: T\ntags: [a]\n";

    private static readonly DiagnosticCode[] NewCodes =
    [
        DiagnosticCode.FrontmatterFenceTrailingBlanks,
        DiagnosticCode.ScalarNotText,
        DiagnosticCode.CustomYamlTag,
        DiagnosticCode.MergeKey,
        DiagnosticCode.YamlVersionDirective,
    ];

    private static ValidationReport ValidateFile(string content)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", content);
        return BundleValidator.Validate(Bundle.Load(tmp.Path));
    }

    private static ValidationReport ValidateFrontmatter(string frontmatter) =>
        ValidateFile("---\n" + frontmatter + "---\nbody\n");

    private static ValidationReport ValidateRootIndex(string index)
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\n" + Complete + "---\nbody\n");
        tmp.Write("index.md", index);
        return BundleValidator.Validate(Bundle.Load(tmp.Path));
    }

    private static List<Diagnostic> Of(ValidationReport report, DiagnosticCode code) =>
        report.Diagnostics.Where(d => d.Code == code).ToList();

    [Fact]
    public void The_new_codes_are_appended_in_order_after_GeneratedMalformed()
    {
        // New members are appended, never inserted: a consumer compares codes by value.
        var first = (int)DiagnosticCode.GeneratedMalformed + 1;
        Assert.Equal(Enumerable.Range(first, NewCodes.Length), NewCodes.Select(c => (int)c));
        Assert.Equal((int)DiagnosticCode.YamlVersionDirective + 1, (int)DiagnosticCode.NotUtf8);
        Assert.Equal((int)DiagnosticCode.NotUtf8 + 1, (int)DiagnosticCode.VerifiedMissingAt);
        Assert.Equal((int)DiagnosticCode.VerifiedMissingAt + 1, (int)DiagnosticCode.ComputationParameterMissingType);
        Assert.Equal((int)DiagnosticCode.ComputationParameterMissingType + 1, (int)DiagnosticCode.ComputationParameterRequiredNotBoolean);
        Assert.Equal((int)DiagnosticCode.ComputationParameterRequiredNotBoolean + 1, (int)DiagnosticCode.SourceInvalidAuthor);
        Assert.Equal((int)DiagnosticCode.SourceInvalidAuthor + 1, (int)DiagnosticCode.ActorSchemeCaseVariant);
        Assert.Equal((int)DiagnosticCode.ActorSchemeCaseVariant + 1, (int)DiagnosticCode.SupersededByNotAPath);
        Assert.Equal((int)DiagnosticCode.SupersededByNotAPath + 1, (int)DiagnosticCode.SupersededByWithoutDeprecated);
        Assert.Equal((int)DiagnosticCode.SupersededByWithoutDeprecated + 1, (int)DiagnosticCode.SupersededByTargetInvalid);
        Assert.Equal((int)DiagnosticCode.SupersededByTargetInvalid + 1, (int)DiagnosticCode.SupersededByCycle);
        Assert.Equal((int)DiagnosticCode.SupersededByCycle + 1, (int)DiagnosticCode.SourceScopeDescriptor);
        Assert.Equal((int)DiagnosticCode.SourceScopeDescriptor + 1, (int)DiagnosticCode.ComputationMalformed);
        Assert.Equal((int)DiagnosticCode.ComputationMalformed + 1, (int)DiagnosticCode.ExecutorReceiptItemIgnored);
        Assert.Equal((int)DiagnosticCode.ExecutorReceiptItemIgnored + 1, (int)DiagnosticCode.BundleMetadataNotText);
        Assert.Equal((int)DiagnosticCode.BundleMetadataNotText + 1, (int)DiagnosticCode.InvalidBundleLicense);
        Assert.Equal((int)DiagnosticCode.InvalidBundleLicense + 1, (int)DiagnosticCode.LogHasFrontmatter);
        Assert.Equal((int)DiagnosticCode.LogHasFrontmatter + 1, (int)DiagnosticCode.LogDayOutOfOrder);
        Assert.Equal((int)DiagnosticCode.LogDayOutOfOrder + 1, (int)DiagnosticCode.LogDateDuplicate);
        Assert.Equal((int)DiagnosticCode.LogDateDuplicate + 1, (int)DiagnosticCode.LogEntryOutsideDay);
        Assert.Equal((int)DiagnosticCode.LogEntryOutsideDay + 1, (int)DiagnosticCode.IndexMissingSectionHeading);
        Assert.Equal((int)DiagnosticCode.IndexMissingSectionHeading + 1, (int)DiagnosticCode.ComputationOutlineLimitReached);
        Assert.Equal(DiagnosticCode.ComputationOutlineLimitReached, Enum.GetValues<DiagnosticCode>().Max());
    }

    [Fact]
    public void A_number_in_a_text_field_warns()
    {
        var report = ValidateFrontmatter(Recommended + "tags: [a]\ntitle: 007\n");

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.ScalarNotText));
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("title", diagnostic.Field);
        Assert.Equal("`title` is read as the number 7, not as text; put the value in quotes to keep it as written (v0.3 §4)", diagnostic.Message);
        Assert.Equal("a", diagnostic.Concept?.ToString());
        Assert.NotNull(diagnostic.Key);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void Each_number_or_boolean_of_a_list_warns()
    {
        var report = ValidateFrontmatter(Recommended + "title: T\ntags: [1, true]\n");

        var diagnostics = Of(report, DiagnosticCode.ScalarNotText);
        Assert.Equal(2, diagnostics.Count);
        Assert.All(diagnostics, d => Assert.Equal("tags", d.Field));
        Assert.Contains("the number 1,", diagnostics[0].Message);
        Assert.Contains("the boolean true,", diagnostics[1].Message);
    }

    [Fact]
    public void A_number_that_prints_long_is_cut_in_the_message()
    {
        // 1e308 displays as 309 characters: a list of them must not make the report huge.
        var report = ValidateFrontmatter(Recommended + "title: T\ntags: [1e308]\n");

        Assert.True(Assert.Single(Of(report, DiagnosticCode.ScalarNotText)).Message.Length < 200);
    }

    [Fact]
    public void A_typed_field_is_never_reported()
    {
        var report = ValidateFrontmatter(
            Complete + "sources: [{resource: x, usage_count: 3}]\nparameters: [{name: p, required: true}]\n");

        Assert.Empty(Of(report, DiagnosticCode.ScalarNotText));
    }

    [Theory]
    [InlineData("type: 1\n", "type")]
    [InlineData("title: 1.5\n", "title")]
    [InlineData("description: false\n", "description")]
    [InlineData("resource: 1\n", "resource")]
    [InlineData("timestamp: 2026\n", "timestamp")]
    [InlineData("tags: [.nan]\n", "tags")]
    [InlineData("tags: 1\n", "tags")] // v0.3 §11.2: a scalar is read as one tag
    [InlineData("status: 1\n", "status")]
    [InlineData("stale_after: 2026\n", "stale_after")]
    [InlineData("generated: {by: 1}\n", "generated.by")]
    [InlineData("generated: {by: human:me, at: 2026}\n", "generated.at")]
    [InlineData("verified: {by: 1}\n", "verified.by")]
    [InlineData("verified: [{by: human:me, at: 2026}]\n", "verified.at")]
    [InlineData("sources: [{id: 1, resource: x}]\n", "sources.id")]
    [InlineData("sources: [{resource: 1}]\n", "sources.resource")]
    [InlineData("sources: [{resource: x, title: 1}]\n", "sources.title")]
    [InlineData("sources: [{resource: x, author: 1}]\n", "sources.author")]
    [InlineData("sources: [{resource: x, last_modified: 2026}]\n", "sources.last_modified")]
    [InlineData("sources: [{resource: x, usage_window: {from: 2026}}]\n", "sources.usage_window.from")]
    [InlineData("sources: [{resource: x, usage_window: {to: 2026}}]\n", "sources.usage_window.to")]
    [InlineData("usage_window: {from: 2026}\n", "usage_window.from")]
    [InlineData("usage_window: {to: 2026}\n", "usage_window.to")]
    [InlineData("runtime: 3.12\n", "runtime")]
    [InlineData("parameters: [{name: 1}]\n", "parameters.name")]
    [InlineData("parameters: [{name: p, type: 1}]\n", "parameters.type")]
    [InlineData("computation: 1\n", "computation")]
    [InlineData("executor: {resource: 1}\n", "executor.resource")]
    [InlineData("executor: {receipt: [1]}\n", "executor.receipt")]
    [InlineData("attester: {resource: 1}\n", "attester.resource")]
    public void Every_field_read_as_text_is_covered(string line, string field)
    {
        var report = ValidateFrontmatter(line.StartsWith("type:", StringComparison.Ordinal) ? line : "type: Note\n" + line);

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.ScalarNotText));
        Assert.Equal(field, diagnostic.Field);
    }

    [Theory]
    [InlineData("title: '007'\n")]
    [InlineData("title: !!str 007\n")]
    [InlineData("title:\n")]
    [InlineData("title: [1]\n")]
    [InlineData("generated: 1\n")] // not a mapping: GeneratedMalformed's case
    [InlineData("okf_version: 1\n")] // read from the root index.md only
    [InlineData("count: 1\n")] // a producer's own key
    public void A_value_not_read_as_text_does_not_warn(string line)
    {
        var report = ValidateFrontmatter("type: Note\n" + line);

        Assert.Empty(Of(report, DiagnosticCode.ScalarNotText));
    }

    [Theory]
    [InlineData("title: !x Hello\n")]
    [InlineData("title: T\nextra: {deep: [{k: !x v}]}\n")]
    [InlineData("title: T\nextra: !x {k: v}\n")]
    [InlineData("title: T\nextra: !x [v]\n")]
    [InlineData("title: T\n!x extra: v\n")]
    [InlineData("title: T\nextra: {? [!x k] : v}\n")]
    public void A_custom_tag_warns(string frontmatter)
    {
        var report = ValidateFrontmatter(Recommended + "tags: [a]\n" + frontmatter);

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.CustomYamlTag));
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("the frontmatter carries the custom YAML tag \"!x\", which producers SHOULD NOT use (v0.3 §4)", diagnostic.Message);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void A_tag_on_the_root_mapping_warns()
    {
        var report = ValidateFile("---\n--- !x\n" + Complete + "---\nbody\n");

        Assert.Contains("\"!x\"", Assert.Single(Of(report, DiagnosticCode.CustomYamlTag)).Message);
    }

    [Fact]
    public void One_tag_warns_once_however_often_it_is_used_and_each_distinct_tag_warns()
    {
        var report = ValidateFrontmatter(Complete + "a: &a !x v\nb: [*a, *a, !x w, !y z]\n");

        var messages = Of(report, DiagnosticCode.CustomYamlTag).Select(d => d.Message).ToList();
        Assert.Equal(2, messages.Count);
        Assert.Contains("\"!x\"", messages[0]);
        Assert.Contains("\"!y\"", messages[1]);
    }

    [Fact]
    public void A_core_schema_tag_does_not_warn()
    {
        var report = ValidateFrontmatter(Complete + "a: !!str 1\nb: !!seq [!!int 2]\nc: ! x\n");

        Assert.Empty(Of(report, DiagnosticCode.CustomYamlTag));
    }

    [Fact]
    public void A_tag_cannot_break_the_one_line_report()
    {
        // %XX escapes of a tag are decoded: this one holds a line feed, a right-to-left
        // override (U+202E) and a line separator (U+2028).
        var report = ValidateFrontmatter(Complete + "a: !x%0A%E2%80%AE%E2%80%A8y v\n");

        var line = Assert.Single(Of(report, DiagnosticCode.CustomYamlTag)).ToString();
        Assert.DoesNotContain(line, c => c is '\n' or '\r' or '\u2028' or '\u202E');
        Assert.Contains("!x\\n\\u202E\\u2028y", line);
    }

    [Fact]
    public void A_long_tag_is_cut_in_the_message()
    {
        var report = ValidateFrontmatter(Complete + "a: !" + new string('x', 5000) + " v\n");

        Assert.True(Assert.Single(Of(report, DiagnosticCode.CustomYamlTag)).Message.Length < 200);
    }

    [Theory]
    [InlineData("<<: {a: 1}\n")]
    [InlineData("extra: [{<<: {a: 1}}]\n")]
    [InlineData("<<: {a: 1}\nextra: {<<: {a: 1}}\n")]
    [InlineData("!!merge <<: {a: 1}\n")]
    public void A_merge_key_warns(string frontmatter)
    {
        var report = ValidateFrontmatter(Complete + frontmatter);

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.MergeKey));
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("the YAML 1.2 core schema has no merge key: `<<` is read as an ordinary key (v0.3 §4)", diagnostic.Message);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void A_merge_sign_that_is_not_a_key_does_not_warn()
    {
        var report = ValidateFrontmatter(Complete + "a: '<<'\nb: [<<]\n!x <<: v\n");

        Assert.Empty(Of(report, DiagnosticCode.MergeKey));
    }

    [Theory]
    [InlineData("1.1")]
    [InlineData("1.3")]
    public void A_yaml_directive_of_another_version_warns(string version)
    {
        var report = ValidateFile($"---\n%YAML {version}\n--- # document\n{Complete}---\nbody\n");

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.YamlVersionDirective));
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal($"the frontmatter declares `%YAML {version}`; it is read as YAML 1.2 with the core schema (v0.3 §4)", diagnostic.Message);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void A_yaml_1_2_directive_does_not_warn()
    {
        var report = ValidateFile($"---\n%YAML 1.2\n--- # document\n{Complete}---\nbody\n");

        Assert.Empty(report.Diagnostics);
    }

    [Theory]
    [InlineData("--- \n")]
    [InlineData("---\t \r\n")]
    [InlineData("--- \r")]
    public void A_first_line_fence_with_trailing_blanks_warns(string firstLine)
    {
        var report = ValidateFile(firstLine + "type: Note\n---\nbody\n");

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.FrontmatterFenceTrailingBlanks));
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("line 1 is `---` followed by spaces or tabs, so the file has no frontmatter (v0.3 §4)", diagnostic.Message);
        Assert.Empty(Of(report, DiagnosticCode.FrontmatterFenceNotAtColumn0));
        Assert.Single(Of(report, DiagnosticCode.MissingType));
    }

    [Theory]
    [InlineData(" --- \n")]
    [InlineData("\uFEFF--- \n")]
    public void A_displaced_fence_keeps_its_one_warning(string firstLine)
    {
        var report = ValidateFile(firstLine + "type: Note\n---\nbody\n");

        Assert.Single(Of(report, DiagnosticCode.FrontmatterFenceNotAtColumn0));
        Assert.Empty(Of(report, DiagnosticCode.FrontmatterFenceTrailingBlanks));
    }

    [Theory]
    [InlineData("---x \n")]
    [InlineData("---- \n")]
    [InlineData("text\n--- \n")]
    public void Another_first_line_does_not_warn(string text)
    {
        var report = ValidateFile(text + "body\n");

        Assert.Empty(Of(report, DiagnosticCode.FrontmatterFenceTrailingBlanks));
    }

    [Fact]
    public void The_root_index_gets_the_same_warnings()
    {
        var report = ValidateRootIndex("---\nokf_version: 0.3\n---\n\n# Listing\n");

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.ScalarNotText));
        Assert.Equal(Severity.Warning, diagnostic.Severity);
        Assert.Equal("okf_version", diagnostic.Field);
        Assert.Contains("0.3", diagnostic.Message);
        Assert.Null(diagnostic.Concept);
        Assert.EndsWith("index.md", diagnostic.Path);
        Assert.NotNull(diagnostic.Key);
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void The_root_index_warns_on_its_directive_its_tags_and_its_merge_key()
    {
        var report = ValidateRootIndex("---\n%YAML 1.1\n--- # document\nokf_version: !x '0.2'\n<<: {a: 1}\n---\n\n# Listing\n");

        Assert.Single(Of(report, DiagnosticCode.YamlVersionDirective));
        Assert.Single(Of(report, DiagnosticCode.CustomYamlTag));
        Assert.Single(Of(report, DiagnosticCode.MergeKey));
        Assert.True(report.IsConformant);
    }

    [Fact]
    public void A_tagged_key_in_the_root_index_is_another_key_and_warns()
    {
        // `!x okf_version` is an extension key (v0.3 §8.1) and still carries a custom tag.
        var report = ValidateRootIndex("---\n!x okf_version: '0.2'\n---\n\n# Listing\n");

        Assert.True(report.IsConformant);
        Assert.Single(Of(report, DiagnosticCode.CustomYamlTag));
        Assert.Empty(Of(report, DiagnosticCode.UnsupportedOkfVersion));
    }

    [Fact]
    public void A_root_index_fence_with_trailing_blanks_warns()
    {
        var report = ValidateRootIndex("--- \nokf_version: '0.2'\n---\n\n# Listing\n");

        var diagnostic = Assert.Single(Of(report, DiagnosticCode.FrontmatterFenceTrailingBlanks));
        Assert.EndsWith("index.md", diagnostic.Path);
        Assert.NotNull(diagnostic.Key);
    }

    [Fact]
    public void A_nested_index_gets_none_of_them()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\n" + Complete + "---\nbody\n");
        tmp.Write("sub/index.md", "---\nokf_version: !x 0.3\n<<: {}\n---\n\n# Listing\n");

        var report = BundleValidator.Validate(Bundle.Load(tmp.Path));

        Assert.Single(Of(report, DiagnosticCode.IndexHasFrontmatter));
        Assert.DoesNotContain(report.Diagnostics, d => NewCodes.Contains(d.Code));
    }

    [Fact]
    public void A_frontmatter_changed_in_code_to_hold_itself_is_still_walked_once()
    {
        using var tmp = new TempDir();
        tmp.Write("a.md", "---\n" + Complete + "x: !x v\n---\nbody\n");
        var bundle = Bundle.Load(tmp.Path);
        var map = Assert.Single(bundle.Concepts).Document.Frontmatter.AsMapping();
        var loop = new YamlMapping();
        loop.Insert("self", loop);
        loop.Insert("<<", map);
        map.Insert("loop", loop);

        var report = BundleValidator.Validate(bundle);

        Assert.Single(Of(report, DiagnosticCode.CustomYamlTag));
        Assert.Single(Of(report, DiagnosticCode.MergeKey));
    }
}
