// SPDX-License-Identifier: LGPL-3.0-or-later
namespace OKF4net.Tests;

/// <summary>Lot 3 §8.4: concept membership is decided at load time (v0.3 §3.2).</summary>
public class ValidatorMembershipTests
{
    [Fact]
    public void Validator_does_not_repeat_the_loads_membership_check()
    {
        // Structural smoke check for removal of an unreachable branch, not proof of validation behaviour.
        // NonConceptFileTests exercises classification and validation through the public load path.
        var source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot(), "src", "OKF4net", "Validate.cs"));
        Assert.DoesNotContain("concept.Document.HasConformantType", source, StringComparison.Ordinal);
    }
}
