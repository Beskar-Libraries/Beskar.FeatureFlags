using Beskar.FeatureFlags.Bucketing;

namespace Beskar.FeatureFlags.Tests;

public sealed class BucketingTests
{
   [Test]
   public async Task MurmurFnvAndFnv1aBucketersAreDeterministicUniformAndSupportLongKeys()
   {
      var murmur = MurmurFnvFlagBucketer.Shared;
      var fnv = Fnv1aFlagBucketer.Shared;

      var longKey = new string('k', 400);
      var longUser = new string('u', 400);

      var m1 = murmur.ComputeBucket(longKey, longUser);
      var m2 = murmur.ComputeBucket(longKey, longUser);
      var f1 = fnv.ComputeBucket(longKey, longUser);
      var f2 = fnv.ComputeBucket(longKey, longUser);

      await Assert.That(m1).IsEqualTo(m2);
      await Assert.That(f1).IsEqualTo(f2);
      await Assert.That(m1).IsGreaterThanOrEqualTo(0);
      await Assert.That(m1).IsLessThan(10_000);

      var hits = 0;
      var overlap = 0;

      for (var i = 0; i < 10_000; i++)
      {
         var user = $"user-{i}";
         var a = murmur.ComputeBucket("flag.one", user);
         var b = murmur.ComputeBucket("flag.two", user);

         if (a < 5000)
         {
            hits++;
         }

         if ((a < 5000) == (b < 5000))
         {
            overlap++;
         }
      }

      await Assert.That(hits).IsGreaterThan(4700);
      await Assert.That(hits).IsLessThan(5300);
      await Assert.That(overlap).IsGreaterThan(4700);
      await Assert.That(overlap).IsLessThan(5300);

      var saltedA = murmur.ComputeBucket("flag.one", "user-42", "salt-a");
      var saltedB = murmur.ComputeBucket("flag.one", "user-42", "salt-b");
      await Assert.That(saltedA).IsNotEqualTo(saltedB);
   }

   [Test]
   public async Task SemVerComparerHandlesPrefixesPrereleasesBuildMetadataAndInvalidInput()
   {
      await Assert.That(SemVerComparer.TryCompare("v2.10.0", "2.9.9", out var c1) && c1 > 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("2.0.0-alpha.1", "2.0.0", out var c2) && c2 < 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("2.0.0+build.123", "2.0.0", out var c3) && c3 == 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("1.2", "1.2.0", out var c4) && c4 == 0).IsTrue();
      await Assert.That(SemVerComparer.TryCompare("not-a-semver", "1.0.0", out _)).IsFalse();
      await Assert.That(SemVerComparer.TryCompare("", "1.0.0", out _)).IsFalse();
   }
}
