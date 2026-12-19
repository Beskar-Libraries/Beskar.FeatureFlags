using System.Text;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.FeatureFlags.EntityFrameworkCore.Entities;
using Beskar.FeatureFlags.Serialization;

namespace Beskar.FeatureFlags.EntityFrameworkCore.Mapping;

/// <summary>
/// Reflection-free mapper converting between domain <see cref="FlagDefinition"/> instances and EF Core <see cref="FlagRecordEntity"/> rows.
/// </summary>
internal static class FlagEntityMapper
{
   private const int MaxFallthroughValueTextLength = 1024;

   public static FlagRecordEntity ToEntity(FlagDefinition definition)
   {
      var jsonBytes = FlagJsonCodec.SerializeDefinition(definition, indented: false);
      var json = Encoding.UTF8.GetString(jsonBytes);

      return new FlagRecordEntity
      {
         Key = definition.Key,
         Namespace = definition.Namespace,
         ValueKind = definition.ValueKind.ToFastString(),
         Enabled = definition.Enabled,
         KillSwitchActive = definition.KillSwitchActive,
         FallthroughValueText = FormatFallthroughValueText(definition),
         DefinitionJson = json,
         Description = definition.Description,
         Version = definition.Version,
         UpdatedAtUtc = definition.UpdatedAtUtc,
         UpdatedBy = definition.UpdatedBy
      };
   }

   public static void ApplyToEntity(FlagRecordEntity entity, FlagDefinition definition)
   {
      var jsonBytes = FlagJsonCodec.SerializeDefinition(definition, indented: false);

      entity.Namespace = definition.Namespace;
      entity.ValueKind = definition.ValueKind.ToFastString();
      entity.Enabled = definition.Enabled;
      entity.KillSwitchActive = definition.KillSwitchActive;
      entity.FallthroughValueText = FormatFallthroughValueText(definition);
      entity.DefinitionJson = Encoding.UTF8.GetString(jsonBytes);
      entity.Description = definition.Description;
      entity.Version = definition.Version;
      entity.UpdatedAtUtc = definition.UpdatedAtUtc;
      entity.UpdatedBy = definition.UpdatedBy;
   }

   private static string FormatFallthroughValueText(FlagDefinition definition)
   {
      var text = definition.FallthroughValue.ToInvariantString();
      return text.Length <= MaxFallthroughValueTextLength
         ? text
         : text[..MaxFallthroughValueTextLength];
   }

   public static bool TryToDefinition(FlagRecordEntity entity, out FlagDefinition? definition)
   {
      if (string.IsNullOrWhiteSpace(entity.DefinitionJson))
      {
         definition = null;
         return false;
      }

      var utf8 = Encoding.UTF8.GetBytes(entity.DefinitionJson);
      return FlagJsonCodec.TryDeserializeDefinition(utf8, out definition);
   }
}
