using Beskar.FeatureFlags.Bucketing;

namespace Beskar.FeatureFlags.Tests;

public sealed class SemVerComparerComprehensiveTests
{
   [Test]
   [Arguments("1.0.0", "2.0.0", -1)]
   [Arguments("2.0.0", "2.1.0", -1)]
   [Arguments("2.1.0", "2.1.1", -1)]
   [Arguments("1.0.0-alpha", "1.0.0", -1)]
   [Arguments("1.0.0-alpha", "1.0.0-alpha.1", -1)]
   [Arguments("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
   [Arguments("1.0.0-alpha.beta", "1.0.0-beta", -1)]
   [Arguments("1.0.0-beta", "1.0.0-beta.2", -1)]
   [Arguments("1.0.0-beta.2", "1.0.0-beta.11", -1)]
   [Arguments("1.0.0-beta.11", "1.0.0-rc.1", -1)]
   [Arguments("1.0.0-rc.1", "1.0.0", -1)]
   [Arguments("1.0.0-1", "1.0.0-alpha", -1)]
   [Arguments("1.0.0-10", "1.0.0-alpha", -1)]
   [Arguments("1.0.0-alpha.1", "1.0.0-alpha.a", -1)]
   [Arguments("1.0.0-alpha.2", "1.0.0-alpha.10", -1)]
   [Arguments("1.0.0-02", "1.0.0-10", -1)]
   [Arguments("1.0.0-rc.9", "1.0.0-rc.10", -1)]
   [Arguments("1.0.0-build.10000000000000000000000", "1.0.0-build.99999999999999999999999", -1)]
   [Arguments("1.0.0-a.b.1", "1.0.0-a.b.2", -1)]
   [Arguments("1.0.0-a.b", "1.0.0-a.b.0", -1)]
   [Arguments("0.9.9", "1.0.0-alpha", -1)]
   [Arguments("1.0.0-alpha", "1.0.0-alpha.0", -1)]
   [Arguments("2.0.0-beta.2", "2.0.0-beta.10", -1)]
   [Arguments("10.0.0", "2.0.0", 1)]
   [Arguments("1.10.0", "1.2.0", 1)]
   [Arguments("1.0.10", "1.0.2", 1)]
   [Arguments("1.0.0-beta.10", "1.0.0-beta.2", 1)]
   [Arguments("1.0.0-alpha", "1.0.0-999", 1)]
   [Arguments("1.0.0", "1.0.0-zz.99", 1)]
   [Arguments("2.0.0-rc.10", "2.0.0-rc.2", 1)]
   public async Task SemVerPrecedenceAndAntisymmetryHoldAcrossSpecMatrix(
      string left,
      string right,
      int expectedSign)
   {
      var okForward = SemVerComparer.TryCompare(left, right, out var forward);
      var okReverse = SemVerComparer.TryCompare(right, left, out var reverse);

      await Assert.That(okForward).IsTrue();
      await Assert.That(okReverse).IsTrue();
      await Assert.That(Math.Sign(forward)).IsEqualTo(expectedSign);
      await Assert.That(Math.Sign(reverse)).IsEqualTo(-expectedSign);
   }

   [Test]
   [Arguments("1.0.0", "1.0.0")]
   [Arguments("v1.0.0", "1.0.0")]
   [Arguments("V1.2.3", "1.2.3")]
   [Arguments("  1.2.3  ", "1.2.3")]
   [Arguments("1.0.0+001", "1.0.0+20130313144700")]
   [Arguments("1.0.0-alpha+001", "1.0.0-alpha+exp.sha.5114f85")]
   [Arguments("1.0.0+build-1", "1.0.0")]
   [Arguments("1.2", "1.2.0")]
   [Arguments("3", "3.0.0")]
   [Arguments("1.0.0-02", "1.0.0-2")]
   [Arguments("1.0.0-00", "1.0.0-0")]
   [Arguments("1.0.0-alpha.01", "1.0.0-alpha.1")]
   [Arguments("v2.0.0-rc.1+sha.abc", "2.0.0-rc.1+sha.def")]
   public async Task SemVerEquivalentVersionsCompareEqual(string left, string right)
   {
      var ok = SemVerComparer.TryCompare(left, right, out var cmp);

      await Assert.That(ok).IsTrue();
      await Assert.That(cmp).IsEqualTo(0);
   }

   [Test]
   [Arguments("")]
   [Arguments("   ")]
   [Arguments("v")]
   [Arguments("V")]
   [Arguments(".1.0")]
   [Arguments("1..0")]
   [Arguments("1.0.")]
   [Arguments("1.2.3.4")]
   [Arguments("-1.0.0")]
   [Arguments("1.-2.0")]
   [Arguments("1.0.-3")]
   [Arguments("1.0.0-")]
   [Arguments("1.0.0-.1")]
   [Arguments("1.0.0-alpha.")]
   [Arguments("1.0.0-alpha..1")]
   [Arguments("v1.0.0-")]
   [Arguments("1.a.0")]
   [Arguments("1.0.b")]
   [Arguments("a.b.c")]
   [Arguments("99999999999999999999.0.0")]
   [Arguments("1.99999999999999999999.0")]
   [Arguments("1.0.99999999999999999999")]
   [Arguments("+build")]
   [Arguments("1.0.0-+build")]
   public async Task SemVerRejectsMalformedVersionStringsOnEitherSide(string invalid)
   {
      await Assert.That(SemVerComparer.TryCompare(invalid, "1.0.0", out _)).IsFalse();
      await Assert.That(SemVerComparer.TryCompare("1.0.0", invalid, out _)).IsFalse();
   }
}
