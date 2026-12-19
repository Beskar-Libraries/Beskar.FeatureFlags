using Beskar.Memory.Code.EnumGenerator.Attributes;

namespace Beskar.FeatureFlags.Contracts.Enums;

/// <summary>
/// Reason describing how a flag evaluation produced its final value.
/// </summary>
[FastEnum]
public enum FlagEvaluationReason : byte
{
   /// <summary>Returned the compile-time or caller-supplied static default.</summary>
   StaticDefault = 0,

   /// <summary>Matched an explicit targeting rule without probabilistic bucketing.</summary>
   RuleMatch = 1,

   /// <summary>Selected deterministically through a percentage or weighted rollout.</summary>
   PercentageRollout = 2,

   /// <summary>Fell through all rules to the flag's active fallthrough value.</summary>
   Fallthrough = 3,

   /// <summary>Flag is disabled and served its off value.</summary>
   Disabled = 4,

   /// <summary>Per-flag emergency kill switch forced the safe fallback value.</summary>
   KillSwitch = 5,

   /// <summary>Global emergency kill switch forced all flags to safe fallback values.</summary>
   GlobalKillSwitch = 6,

   /// <summary>One or more prerequisite flags did not evaluate to their expected value.</summary>
   PrerequisiteFailed = 7,

   /// <summary>Current UTC time is outside the flag's active schedule window.</summary>
   ScheduleInactive = 8,

   /// <summary>Flag key was not found in the active store snapshot.</summary>
   FlagNotFound = 9,

   /// <summary>Stored value kind did not match the requested evaluation type.</summary>
   TypeMismatch = 10,

   /// <summary>Unexpected error forced fallback to the safe default.</summary>
   Error = 11
}
