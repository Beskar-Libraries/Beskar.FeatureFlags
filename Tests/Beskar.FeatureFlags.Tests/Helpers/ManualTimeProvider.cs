namespace Beskar.FeatureFlags.Tests.Helpers;

public sealed class ManualTimeProvider : TimeProvider
{
   private DateTimeOffset _utcNow;

   public ManualTimeProvider(DateTimeOffset startUtc)
   {
      _utcNow = startUtc;
   }

   public override DateTimeOffset GetUtcNow() => _utcNow;

   public void Advance(TimeSpan delta)
      => _utcNow = _utcNow.Add(delta);
}
