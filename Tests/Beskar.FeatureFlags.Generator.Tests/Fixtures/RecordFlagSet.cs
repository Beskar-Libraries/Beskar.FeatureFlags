using Beskar.FeatureFlags.Contracts.Attributes;
using Beskar.FeatureFlags.Contracts.Models;

namespace Beskar.FeatureFlags.Generator.Tests.Fixtures;

[FlagSet(Prefix = "rec", Namespace = "ops")]
public sealed partial record RecordFlagSet
{
   [FeatureFlag("default-on", DefaultValue = true, Description = "Line1\nLine2 \"quoted\"")]
   public partial bool DefaultOnFeature(FlagContext? context = null);

   [LiveConfig("live-bool", DefaultValue = true)]
   public partial bool LiveBoolConfig(FlagContext? context = null);

   [LiveConfig("ratio", DefaultValue = 0.25d, MinValue = 0.0d, MaxValue = 1.0d)]
   public partial double Ratio(FlagContext? context = null);

   [LiveConfig("retries", DefaultValue = 3, MinValue = 1, MaxValue = 10)]
   public partial int Retries(FlagContext? context = null);

   [LiveConfig("bytes", DefaultValue = 1024L, MinValue = 256, MaxValue = 4096)]
   public partial long Bytes(FlagContext? context = null);

   [LiveConfig("fee", DefaultValue = "0.05", MinValue = 0.0, MaxValue = 0.25)]
   public partial decimal Fee(FlagContext? context = null);

   [LiveConfig("delay", DefaultValue = "00:00:02", MinValue = 100, MaxValue = 5000)]
   public partial TimeSpan Delay(FlagContext? context = null);

   [LiveConfig("escaped-text", DefaultValue = "tab\tquote\"slash\\nl\nend")]
   public partial string EscapedText(FlagContext? context = null);
}
