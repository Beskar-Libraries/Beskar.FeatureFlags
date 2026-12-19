using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.FeatureFlags.Contracts.Enums;

/// <summary>
/// Kind of mutation applied to a flag store.
/// </summary>
[FastEnum]
public enum FlagChangeKind : byte
{
   /// <summary>A new flag definition was created.</summary>
   Created = 0,

   /// <summary>An existing flag definition was updated.</summary>
   Updated = 1,

   /// <summary>A flag definition was removed.</summary>
   Deleted = 2,

   /// <summary>A per-flag kill switch was activated or cleared.</summary>
   KillSwitchToggled = 3,

   /// <summary>The global emergency kill switch was activated or cleared.</summary>
   GlobalKillSwitchToggled = 4,

   /// <summary>The entire flag snapshot was reloaded from a backing source.</summary>
   Reloaded = 5
}
