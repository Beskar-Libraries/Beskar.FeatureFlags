using System.Globalization;
using System.Text.Json;
using Beskar.FeatureFlags.Contracts.Enums;
using Beskar.FeatureFlags.Contracts.Models;
using Beskar.Memory.Pools;

namespace Beskar.FeatureFlags.Serialization;

/// <summary>
/// Reflection-free, NativeAOT-safe UTF-8 JSON serializer and deserializer for flag definitions and snapshots backed by <see cref="DisposableObjectPool{T}"/>.
/// </summary>
public static class FlagJsonCodec
{
   private static readonly DisposableObjectPool<FlagCodecBuffer> CompactPool = new(
      new ObjectPoolOptions<FlagCodecBuffer>
      {
         FactoryFunc = static () => new FlagCodecBuffer(indented: false),
         ReturnFunc = static state => state.TryReset(),
         MaxSize = 64
      });

   private static readonly DisposableObjectPool<FlagCodecBuffer> IndentedPool = new(
      new ObjectPoolOptions<FlagCodecBuffer>
      {
         FactoryFunc = static () => new FlagCodecBuffer(indented: true),
         ReturnFunc = static state => state.TryReset(),
         MaxSize = 32
      });

   /// <summary>Serializes a single <see cref="FlagDefinition"/> to UTF-8 JSON bytes.</summary>
   public static byte[] SerializeDefinition(FlagDefinition definition, bool indented = false)
   {
      ArgumentNullException.ThrowIfNull(definition);

      var pool = indented ? IndentedPool : CompactPool;
      using var rental = pool.Rent();
      var state = rental.Value;

      state.Reset();
      WriteDefinition(state.Writer, definition);
      state.Writer.Flush();

      return state.Buffer.WrittenSpan.ToArray();
   }

   /// <summary>Serializes a complete snapshot document (global kill switch + flag array) to UTF-8 JSON bytes.</summary>
   public static byte[] SerializeSnapshot(FlagSnapshot snapshot, bool indented = true)
   {
      ArgumentNullException.ThrowIfNull(snapshot);

      var pool = indented ? IndentedPool : CompactPool;
      using var rental = pool.Rent();
      var state = rental.Value;

      state.Reset();
      var writer = state.Writer;

      writer.WriteStartObject();
      writer.WriteNumber("version"u8, snapshot.Version);
      writer.WriteBoolean("globalKillSwitch"u8, snapshot.GlobalKillSwitchActive);
      writer.WriteString("capturedAtUtc"u8, snapshot.CapturedAtUtc.ToString("O", CultureInfo.InvariantCulture));
      writer.WriteStartArray("flags"u8);

      foreach (var pair in snapshot.Flags)
      {
         WriteDefinition(writer, pair.Value);
      }

      writer.WriteEndArray();
      writer.WriteEndObject();
      writer.Flush();

      return state.Buffer.WrittenSpan.ToArray();
   }

   /// <summary>Attempts to deserialize a single <see cref="FlagDefinition"/> from UTF-8 JSON bytes.</summary>
   public static bool TryDeserializeDefinition(ReadOnlySpan<byte> utf8Json, out FlagDefinition? definition)
   {
      definition = null;

      if (utf8Json.IsEmpty)
      {
         return false;
      }

      try
      {
         var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
         {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
         });

         if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
         {
            return false;
         }

         definition = ReadDefinition(ref reader);
         return definition is not null;
      }
      catch (JsonException)
      {
         definition = null;
         return false;
      }
   }

   /// <summary>Attempts to deserialize a snapshot file document containing global kill switch state and flags.</summary>
   public static bool TryDeserializeSnapshotDocument(
      ReadOnlySpan<byte> utf8Json,
      out bool globalKillSwitchActive,
      out List<FlagDefinition> definitions)
   {
      globalKillSwitchActive = false;
      definitions = [];

      if (utf8Json.IsEmpty)
      {
         return false;
      }

      try
      {
         var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions
         {
            AllowTrailingCommas = true,
            CommentHandling = JsonCommentHandling.Skip
         });

         if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
         {
            return false;
         }

         while (reader.Read())
         {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
               break;
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("globalKillSwitch"u8))
            {
               if (!reader.Read())
               {
                  definitions.Clear();
                  return false;
               }

               if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
               {
                  globalKillSwitchActive = reader.TokenType == JsonTokenType.True;
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("flags"u8))
            {
               if (!reader.Read())
               {
                  definitions.Clear();
                  return false;
               }

               if (reader.TokenType == JsonTokenType.StartArray)
               {
                  while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                  {
                     if (reader.TokenType == JsonTokenType.StartObject)
                     {
                        var def = ReadDefinition(ref reader);

                        if (def is null)
                        {
                           definitions.Clear();
                           return false;
                        }

                        definitions.Add(def);
                     }
                     else
                     {
                        SkipIfContainer(ref reader);
                     }
                  }
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else
            {
               if (!reader.Read())
               {
                  definitions.Clear();
                  return false;
               }

               SkipIfContainer(ref reader);
            }
         }

         return true;
      }
      catch (JsonException)
      {
         definitions.Clear();
         return false;
      }
   }

   private static void WriteDefinition(Utf8JsonWriter writer, FlagDefinition def)
   {
      writer.WriteStartObject();
      writer.WriteString("key"u8, def.Key);
      writer.WriteString("namespace"u8, def.Namespace);
      writer.WriteString("valueKind"u8, def.ValueKind.ToFastString());
      writer.WriteBoolean("enabled"u8, def.Enabled);
      writer.WriteBoolean("killSwitchActive"u8, def.KillSwitchActive);

      WriteFlagValueProperty(writer, "killSwitchValue"u8, def.KillSwitchValue);
      WriteFlagValueProperty(writer, "offValue"u8, def.OffValue);
      WriteFlagValueProperty(writer, "fallthroughValue"u8, def.FallthroughValue);

      if (def.FallthroughVariantKey is not null)
      {
         writer.WriteString("fallthroughVariantKey"u8, def.FallthroughVariantKey);
      }

      if (def.FallthroughRolloutBasisPoints.HasValue)
      {
         writer.WriteNumber("fallthroughRolloutBasisPoints"u8, def.FallthroughRolloutBasisPoints.Value);
      }

      if (def.FallthroughVariants is { Count: > 0 })
      {
         writer.WriteStartArray("fallthroughVariants"u8);

         for (var i = 0; i < def.FallthroughVariants.Count; i++)
         {
            WriteVariantWeight(writer, def.FallthroughVariants[i]);
         }

         writer.WriteEndArray();
      }

      writer.WriteString("bucketAttribute"u8, def.BucketAttribute);

      if (def.BucketingSalt is not null)
      {
         writer.WriteString("bucketingSalt"u8, def.BucketingSalt);
      }

      if (def.Rules.Count > 0)
      {
         writer.WriteStartArray("rules"u8);

         for (var i = 0; i < def.Rules.Count; i++)
         {
            WriteRule(writer, def.Rules[i]);
         }

         writer.WriteEndArray();
      }

      if (def.Prerequisites.Count > 0)
      {
         writer.WriteStartArray("prerequisites"u8);

         for (var i = 0; i < def.Prerequisites.Count; i++)
         {
            var prereq = def.Prerequisites[i];
            writer.WriteStartObject();
            writer.WriteString("flagKey"u8, prereq.FlagKey);
            WriteFlagValueProperty(writer, "expectedValue"u8, prereq.ExpectedValue);
            writer.WriteEndObject();
         }

         writer.WriteEndArray();
      }

      if (def.Schedule.HasValue)
      {
         writer.WriteStartObject("schedule"u8);

         if (def.Schedule.Value.StartsAtUtc.HasValue)
         {
            writer.WriteString("startsAtUtc"u8, def.Schedule.Value.StartsAtUtc.Value.ToString("O", CultureInfo.InvariantCulture));
         }

         if (def.Schedule.Value.EndsAtUtc.HasValue)
         {
            writer.WriteString("endsAtUtc"u8, def.Schedule.Value.EndsAtUtc.Value.ToString("O", CultureInfo.InvariantCulture));
         }

         writer.WriteEndObject();
      }

      if (def.Description is not null)
      {
         writer.WriteString("description"u8, def.Description);
      }

      if (def.Tags.Count > 0)
      {
         writer.WriteStartArray("tags"u8);

         for (var i = 0; i < def.Tags.Count; i++)
         {
            writer.WriteStringValue(def.Tags[i]);
         }

         writer.WriteEndArray();
      }

      writer.WriteNumber("version"u8, def.Version);
      writer.WriteString("updatedAtUtc"u8, def.UpdatedAtUtc.ToString("O", CultureInfo.InvariantCulture));

      if (def.UpdatedBy is not null)
      {
         writer.WriteString("updatedBy"u8, def.UpdatedBy);
      }

      writer.WriteEndObject();
   }

   private static void WriteRule(Utf8JsonWriter writer, FlagRule rule)
   {
      writer.WriteStartObject();
      writer.WriteString("id"u8, rule.Id);

      if (rule.Description is not null)
      {
         writer.WriteString("description"u8, rule.Description);
      }

      if (rule.Conditions.Count > 0)
      {
         writer.WriteStartArray("conditions"u8);

         for (var i = 0; i < rule.Conditions.Count; i++)
         {
            var cond = rule.Conditions[i];
            writer.WriteStartObject();
            writer.WriteString("attribute"u8, cond.Attribute);
            writer.WriteString("operator"u8, cond.Operator.ToFastString());

            if (cond.Value is not null)
            {
               writer.WriteString("value"u8, cond.Value);
            }

            if (cond.Values is { Count: > 0 })
            {
               writer.WriteStartArray("values"u8);

               for (var j = 0; j < cond.Values.Count; j++)
               {
                  writer.WriteStringValue(cond.Values[j]);
               }

               writer.WriteEndArray();
            }

            if (cond.CaseSensitive)
            {
               writer.WriteBoolean("caseSensitive"u8, true);
            }

            writer.WriteEndObject();
         }

         writer.WriteEndArray();
      }

      if (rule.ServeValue.HasValue)
      {
         WriteFlagValueProperty(writer, "serveValue"u8, rule.ServeValue);
      }

      if (rule.VariantKey is not null)
      {
         writer.WriteString("variantKey"u8, rule.VariantKey);
      }

      if (rule.RolloutBasisPoints.HasValue)
      {
         writer.WriteNumber("rolloutBasisPoints"u8, rule.RolloutBasisPoints.Value);
      }

      if (rule.RolloutVariants is { Count: > 0 })
      {
         writer.WriteStartArray("rolloutVariants"u8);

         for (var i = 0; i < rule.RolloutVariants.Count; i++)
         {
            WriteVariantWeight(writer, rule.RolloutVariants[i]);
         }

         writer.WriteEndArray();
      }

      if (rule.BucketAttribute is not null)
      {
         writer.WriteString("bucketAttribute"u8, rule.BucketAttribute);
      }

      writer.WriteEndObject();
   }

   private static void WriteVariantWeight(Utf8JsonWriter writer, FlagVariantWeight variant)
   {
      writer.WriteStartObject();
      writer.WriteString("variantKey"u8, variant.VariantKey);
      WriteFlagValueProperty(writer, "value"u8, variant.Value);
      writer.WriteNumber("weightBasisPoints"u8, variant.WeightBasisPoints);
      writer.WriteEndObject();
   }

   private static void WriteFlagValueProperty(Utf8JsonWriter writer, ReadOnlySpan<byte> propertyName, FlagValue value)
   {
      if (!value.HasValue)
      {
         return;
      }

      writer.WritePropertyName(propertyName);
      WriteFlagValueObject(writer, value);
   }

   private static void WriteFlagValueObject(Utf8JsonWriter writer, FlagValue value)
   {
      writer.WriteStartObject();
      writer.WriteString("k"u8, value.Kind.ToFastString());

      switch (value.Kind)
      {
         case FlagValueKind.Boolean when value.TryGetBoolean(out var b):
            writer.WriteBoolean("v"u8, b);
            break;

         case FlagValueKind.Int32 when value.TryGetInt32(out var iv):
            writer.WriteNumber("v"u8, iv);
            break;

         case FlagValueKind.Int64 when value.TryGetInt64(out var lv):
            writer.WriteNumber("v"u8, lv);
            break;

         case FlagValueKind.Double when value.TryGetDouble(out var dv):
            writer.WriteNumber("v"u8, dv);
            break;

         case FlagValueKind.Decimal when value.TryGetDecimal(out var dec):
            writer.WriteString("v"u8, dec.ToString(CultureInfo.InvariantCulture));
            break;

         case FlagValueKind.String when value.TryGetString(out var sv):
            writer.WriteString("v"u8, sv);
            break;

         case FlagValueKind.TimeSpan when value.TryGetTimeSpan(out var ts):
            writer.WriteString("v"u8, ts.ToString("c", CultureInfo.InvariantCulture));
            break;

         case FlagValueKind.DateTimeOffset when value.TryGetDateTimeOffset(out var dto):
            writer.WriteString("v"u8, dto.ToString("O", CultureInfo.InvariantCulture));
            break;

         case FlagValueKind.Json when value.TryGetJson(out var rawJson):
            writer.WriteString("v"u8, rawJson);
            break;
      }

      writer.WriteEndObject();
   }

   private static FlagDefinition? ReadDefinition(ref Utf8JsonReader reader, FlagValueKind? knownValueKind = null)
   {
      var replayReader = reader;

      string? key = null;
      var @namespace = "default";
      var valueKind = knownValueKind ?? FlagValueKind.Boolean;
      var hasExplicitValueKind = knownValueKind.HasValue;
      var usedShorthandBeforeKind = false;
      var enabled = true;
      var killSwitchActive = false;
      var killSwitchValue = FlagValue.None;
      var offValue = FlagValue.None;
      var fallthroughValue = FlagValue.None;
      string? fallthroughVariantKey = null;
      int? fallthroughRollout = null;
      List<FlagVariantWeight>? fallthroughVariants = null;
      var bucketAttribute = "userId";
      string? bucketingSalt = null;
      List<FlagRule>? rules = null;
      List<FlagPrerequisite>? prerequisites = null;
      FlagScheduleWindow? schedule = null;
      string? description = null;
      List<string>? tags = null;
      long version = 1;
      var updatedAtUtc = DateTimeOffset.UnixEpoch;
      string? updatedBy = null;
      var invalid = false;

      while (reader.Read())
      {
         if (reader.TokenType == JsonTokenType.EndObject)
         {
            break;
         }

         if (reader.TokenType != JsonTokenType.PropertyName)
         {
            continue;
         }

         if (reader.ValueTextEquals("key"u8))
         {
            if (!reader.Read() || reader.TokenType != JsonTokenType.String)
            {
               SkipIfContainer(ref reader);
               invalid = true;
               continue;
            }

            key = reader.GetString();
         }
         else if (reader.ValueTextEquals("namespace"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               @namespace = reader.GetString() ?? "default";
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("valueKind"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               var kindText = reader.GetString();

               if (kindText is not null && FlagValueKindExtensions.TryFastParseCase(kindText, out var parsedKind))
               {
                  valueKind = parsedKind;
                  hasExplicitValueKind = true;
               }
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("enabled"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
            {
               enabled = reader.TokenType == JsonTokenType.True;
            }
            else
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("killSwitchActive"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
            {
               killSwitchActive = reader.TokenType == JsonTokenType.True;
            }
            else
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("killSwitchValue"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (!hasExplicitValueKind && reader.TokenType is JsonTokenType.Number or JsonTokenType.String)
            {
               usedShorthandBeforeKind = true;
            }

            killSwitchValue = ReadFlagValue(ref reader, valueKind);
         }
         else if (reader.ValueTextEquals("offValue"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (!hasExplicitValueKind && reader.TokenType is JsonTokenType.Number or JsonTokenType.String)
            {
               usedShorthandBeforeKind = true;
            }

            offValue = ReadFlagValue(ref reader, valueKind);
         }
         else if (reader.ValueTextEquals("fallthroughValue"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (!hasExplicitValueKind && reader.TokenType is JsonTokenType.Number or JsonTokenType.String)
            {
               usedShorthandBeforeKind = true;
            }

            fallthroughValue = ReadFlagValue(ref reader, valueKind);
         }
         else if (reader.ValueTextEquals("fallthroughVariantKey"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               fallthroughVariantKey = reader.GetString();
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("fallthroughRolloutBasisPoints"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var parsedRollout))
            {
               fallthroughRollout = parsedRollout;
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("fallthroughVariants"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (!hasExplicitValueKind)
            {
               usedShorthandBeforeKind = true;
            }

            fallthroughVariants = ReadVariantList(ref reader, valueKind);
         }
         else if (reader.ValueTextEquals("bucketAttribute"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               bucketAttribute = reader.GetString() ?? "userId";
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("bucketingSalt"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               bucketingSalt = reader.GetString();
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("rules"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (!hasExplicitValueKind)
            {
               usedShorthandBeforeKind = true;
            }

            rules = ReadRuleList(ref reader, valueKind);
         }
         else if (reader.ValueTextEquals("prerequisites"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            prerequisites = ReadPrerequisiteList(ref reader);
         }
         else if (reader.ValueTextEquals("schedule"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            schedule = ReadSchedule(ref reader);
         }
         else if (reader.ValueTextEquals("description"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               description = reader.GetString();
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("tags"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            tags = ReadStringList(ref reader);
         }
         else if (reader.ValueTextEquals("version"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var parsedVersion))
            {
               version = parsedVersion;
            }
            else
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("updatedAtUtc"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               var dt = reader.GetString();

               if (dt is not null && DateTimeOffset.TryParse(dt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
               {
                  updatedAtUtc = parsed;
               }
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else if (reader.ValueTextEquals("updatedBy"u8))
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               updatedBy = reader.GetString();
            }
            else if (reader.TokenType != JsonTokenType.Null)
            {
               SkipIfContainer(ref reader);
               invalid = true;
            }
         }
         else
         {
            if (!reader.Read())
            {
               invalid = true;
               break;
            }

            SkipIfContainer(ref reader);
         }
      }

      if (invalid || string.IsNullOrWhiteSpace(key))
      {
         return null;
      }

      if (!knownValueKind.HasValue && hasExplicitValueKind && usedShorthandBeforeKind)
      {
         return ReadDefinition(ref replayReader, valueKind);
      }

      return new FlagDefinition
      {
         Key = key,
         Namespace = @namespace,
         ValueKind = valueKind,
         Enabled = enabled,
         KillSwitchActive = killSwitchActive,
         KillSwitchValue = killSwitchValue,
         OffValue = offValue,
         FallthroughValue = fallthroughValue,
         FallthroughVariantKey = fallthroughVariantKey,
         FallthroughRolloutBasisPoints = fallthroughRollout,
         FallthroughVariants = fallthroughVariants,
         BucketAttribute = bucketAttribute,
         BucketingSalt = bucketingSalt,
         Rules = rules is not null ? rules : [],
         Prerequisites = prerequisites is not null ? prerequisites : [],
         Schedule = schedule,
         Description = description,
         Tags = tags is not null ? tags : [],
         Version = version,
         UpdatedAtUtc = updatedAtUtc,
         UpdatedBy = updatedBy
      };
   }

   private static FlagValue ReadFlagValue(ref Utf8JsonReader reader, FlagValueKind fallbackKind)
   {
      if (reader.TokenType == JsonTokenType.True)
      {
         return FlagValue.True;
      }

      if (reader.TokenType == JsonTokenType.False)
      {
         return FlagValue.False;
      }

      if (reader.TokenType == JsonTokenType.String)
      {
         var text = reader.GetString() ?? string.Empty;
         return ParseStringForKind(fallbackKind, text);
      }

      if (reader.TokenType == JsonTokenType.Number)
      {
         return fallbackKind switch
         {
            FlagValueKind.Int32 when reader.TryGetInt32(out var iv) => FlagValue.FromInt32(iv),
            FlagValueKind.Int64 when reader.TryGetInt64(out var lv) => FlagValue.FromInt64(lv),
            FlagValueKind.Decimal when reader.TryGetDecimal(out var dec) => FlagValue.FromDecimal(dec),
            FlagValueKind.TimeSpan when reader.TryGetInt64(out var ticks) => FlagValue.FromTimeSpan(TimeSpan.FromTicks(ticks)),
            _ when reader.TryGetDouble(out var dv) => FlagValue.FromDouble(dv),
            _ => FlagValue.None
         };
      }

      if (reader.TokenType != JsonTokenType.StartObject)
      {
         SkipIfContainer(ref reader);
         return FlagValue.None;
      }

      var kind = fallbackKind;
      var hasBool = false;
      var boolVal = false;
      var hasInt64 = false;
      long int64Val = 0;
      var hasDouble = false;
      double doubleVal = 0;
      var hasDecimal = false;
      var decimalVal = 0m;
      string? stringVal = null;

      while (reader.Read())
      {
         if (reader.TokenType == JsonTokenType.EndObject)
         {
            break;
         }

         if (reader.TokenType != JsonTokenType.PropertyName)
         {
            continue;
         }

         if (reader.ValueTextEquals("k"u8))
         {
            if (!reader.Read())
            {
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               var kText = reader.GetString();

               if (kText is not null && FlagValueKindExtensions.TryFastParseCase(kText, out var parsed))
               {
                  kind = parsed;
               }
            }
            else
            {
               SkipIfContainer(ref reader);
            }
         }
         else if (reader.ValueTextEquals("v"u8))
         {
            if (!reader.Read())
            {
               break;
            }

            switch (reader.TokenType)
            {
               case JsonTokenType.True:
                  hasBool = true;
                  boolVal = true;
                  break;

               case JsonTokenType.False:
                  hasBool = true;
                  boolVal = false;
                  break;

               case JsonTokenType.String:
                  stringVal = reader.GetString() ?? string.Empty;
                  break;

               case JsonTokenType.Number:
                  if (reader.TryGetInt64(out var lv))
                  {
                     hasInt64 = true;
                     int64Val = lv;
                  }

                  if (reader.TryGetDecimal(out var dec))
                  {
                     hasDecimal = true;
                     decimalVal = dec;
                  }

                  if (reader.TryGetDouble(out var dv))
                  {
                     hasDouble = true;
                     doubleVal = dv;
                  }

                  break;

               default:
                  SkipIfContainer(ref reader);
                  break;
            }
         }
         else
         {
            if (!reader.Read())
            {
               break;
            }

            SkipIfContainer(ref reader);
         }
      }

      return kind switch
      {
         FlagValueKind.Boolean when hasBool => FlagValue.FromBoolean(boolVal),
         FlagValueKind.Int32 when hasInt64 && int64Val is >= int.MinValue and <= int.MaxValue => FlagValue.FromInt32((int)int64Val),
         FlagValueKind.Int64 when hasInt64 => FlagValue.FromInt64(int64Val),
         FlagValueKind.Double when hasDouble => FlagValue.FromDouble(doubleVal),
         FlagValueKind.Decimal when stringVal is not null && decimal.TryParse(stringVal, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedDec) => FlagValue.FromDecimal(parsedDec),
         FlagValueKind.Decimal when hasDecimal => FlagValue.FromDecimal(decimalVal),
         FlagValueKind.String when stringVal is not null => FlagValue.FromString(stringVal),
         FlagValueKind.TimeSpan when stringVal is not null && TimeSpan.TryParse(stringVal, CultureInfo.InvariantCulture, out var parsedTs) => FlagValue.FromTimeSpan(parsedTs),
         FlagValueKind.TimeSpan when hasInt64 => FlagValue.FromTimeSpan(TimeSpan.FromTicks(int64Val)),
         FlagValueKind.DateTimeOffset when stringVal is not null && DateTimeOffset.TryParse(stringVal, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDto) => FlagValue.FromDateTimeOffset(parsedDto),
         FlagValueKind.Json when stringVal is not null => FlagValue.FromJson(stringVal),
         _ => FlagValue.None
      };
   }

   private static FlagValue ParseStringForKind(FlagValueKind kind, string text)
      => kind switch
      {
         FlagValueKind.Decimal when decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var dec) => FlagValue.FromDecimal(dec),
         FlagValueKind.TimeSpan when TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var ts) => FlagValue.FromTimeSpan(ts),
         FlagValueKind.DateTimeOffset when DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto) => FlagValue.FromDateTimeOffset(dto),
         FlagValueKind.Json => FlagValue.FromJson(text),
         _ => FlagValue.FromString(text)
      };

   private static List<FlagVariantWeight> ReadVariantList(ref Utf8JsonReader reader, FlagValueKind fallbackKind)
   {
      var list = new List<FlagVariantWeight>();

      if (reader.TokenType != JsonTokenType.StartArray)
      {
         SkipIfContainer(ref reader);
         return list;
      }

      while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
      {
         if (reader.TokenType != JsonTokenType.StartObject)
         {
            SkipIfContainer(ref reader);
            continue;
         }

         string? variantKey = null;
         var value = FlagValue.None;
         var weight = 0;

         while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
         {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("variantKey"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  variantKey = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("value"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               value = ReadFlagValue(ref reader, fallbackKind);
            }
            else if (reader.ValueTextEquals("weightBasisPoints"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var parsedWeight))
               {
                  weight = parsedWeight;
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else
            {
               if (!reader.Read())
               {
                  break;
               }

               SkipIfContainer(ref reader);
            }
         }

         if (!string.IsNullOrEmpty(variantKey))
         {
            list.Add(new FlagVariantWeight
            {
               VariantKey = variantKey,
               Value = value,
               WeightBasisPoints = weight
            });
         }
      }

      return list;
   }

   private static List<FlagRule> ReadRuleList(ref Utf8JsonReader reader, FlagValueKind fallbackKind)
   {
      var list = new List<FlagRule>();

      if (reader.TokenType != JsonTokenType.StartArray)
      {
         SkipIfContainer(ref reader);
         return list;
      }

      while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
      {
         if (reader.TokenType != JsonTokenType.StartObject)
         {
            SkipIfContainer(ref reader);
            continue;
         }

         string? id = null;
         string? desc = null;
         List<FlagCondition>? conditions = null;
         var serveValue = FlagValue.None;
         string? variantKey = null;
         int? rolloutBp = null;
         List<FlagVariantWeight>? rolloutVariants = null;
         string? bucketAttr = null;

         while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
         {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("id"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  id = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("description"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  desc = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("conditions"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               conditions = ReadConditionList(ref reader);
            }
            else if (reader.ValueTextEquals("serveValue"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               serveValue = ReadFlagValue(ref reader, fallbackKind);
            }
            else if (reader.ValueTextEquals("variantKey"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  variantKey = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("rolloutBasisPoints"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var parsedBp))
               {
                  rolloutBp = parsedBp;
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("rolloutVariants"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               rolloutVariants = ReadVariantList(ref reader, fallbackKind);
            }
            else if (reader.ValueTextEquals("bucketAttribute"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  bucketAttr = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else
            {
               if (!reader.Read())
               {
                  break;
               }

               SkipIfContainer(ref reader);
            }
         }

         if (!string.IsNullOrEmpty(id))
         {
            list.Add(new FlagRule
            {
               Id = id,
               Description = desc,
               Conditions = conditions is not null ? conditions : [],
               ServeValue = serveValue,
               VariantKey = variantKey,
               RolloutBasisPoints = rolloutBp,
               RolloutVariants = rolloutVariants,
               BucketAttribute = bucketAttr
            });
         }
      }

      return list;
   }

   private static List<FlagCondition> ReadConditionList(ref Utf8JsonReader reader)
   {
      var list = new List<FlagCondition>();

      if (reader.TokenType != JsonTokenType.StartArray)
      {
         SkipIfContainer(ref reader);
         return list;
      }

      while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
      {
         if (reader.TokenType != JsonTokenType.StartObject)
         {
            SkipIfContainer(ref reader);
            continue;
         }

         string? attribute = null;
         var op = FlagRuleOperator.Equals;
         string? value = null;
         List<string>? values = null;
         var caseSensitive = false;

         while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
         {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("attribute"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  attribute = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("operator"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  var opText = reader.GetString();

                  if (opText is not null && FlagRuleOperatorExtensions.TryFastParseCase(opText, out var parsedOp))
                  {
                     op = parsedOp;
                  }
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("value"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  value = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("values"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               values = ReadStringList(ref reader);
            }
            else if (reader.ValueTextEquals("caseSensitive"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType is JsonTokenType.True or JsonTokenType.False)
               {
                  caseSensitive = reader.TokenType == JsonTokenType.True;
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else
            {
               if (!reader.Read())
               {
                  break;
               }

               SkipIfContainer(ref reader);
            }
         }

         if (!string.IsNullOrEmpty(attribute))
         {
            list.Add(new FlagCondition
            {
               Attribute = attribute,
               Operator = op,
               Value = value,
               Values = values,
               CaseSensitive = caseSensitive
            });
         }
      }

      return list;
   }

   private static List<FlagPrerequisite> ReadPrerequisiteList(ref Utf8JsonReader reader)
   {
      var list = new List<FlagPrerequisite>();

      if (reader.TokenType != JsonTokenType.StartArray)
      {
         SkipIfContainer(ref reader);
         return list;
      }

      while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
      {
         if (reader.TokenType != JsonTokenType.StartObject)
         {
            SkipIfContainer(ref reader);
            continue;
         }

         string? flagKey = null;
         var expected = FlagValue.None;

         while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
         {
            if (reader.TokenType != JsonTokenType.PropertyName)
            {
               continue;
            }

            if (reader.ValueTextEquals("flagKey"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               if (reader.TokenType == JsonTokenType.String)
               {
                  flagKey = reader.GetString();
               }
               else
               {
                  SkipIfContainer(ref reader);
               }
            }
            else if (reader.ValueTextEquals("expectedValue"u8))
            {
               if (!reader.Read())
               {
                  break;
               }

               expected = ReadFlagValue(ref reader, FlagValueKind.Boolean);
            }
            else
            {
               if (!reader.Read())
               {
                  break;
               }

               SkipIfContainer(ref reader);
            }
         }

         if (!string.IsNullOrEmpty(flagKey))
         {
            list.Add(new FlagPrerequisite
            {
               FlagKey = flagKey,
               ExpectedValue = expected
            });
         }
      }

      return list;
   }

   private static FlagScheduleWindow? ReadSchedule(ref Utf8JsonReader reader)
   {
      if (reader.TokenType != JsonTokenType.StartObject)
      {
         SkipIfContainer(ref reader);
         return null;
      }

      DateTimeOffset? starts = null;
      DateTimeOffset? ends = null;

      while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
      {
         if (reader.TokenType != JsonTokenType.PropertyName)
         {
            continue;
         }

         if (reader.ValueTextEquals("startsAtUtc"u8))
         {
            if (!reader.Read())
            {
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               var text = reader.GetString();

               if (text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
               {
                  starts = parsed;
               }
            }
            else
            {
               SkipIfContainer(ref reader);
            }
         }
         else if (reader.ValueTextEquals("endsAtUtc"u8))
         {
            if (!reader.Read())
            {
               break;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
               var text = reader.GetString();

               if (text is not null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
               {
                  ends = parsed;
               }
            }
            else
            {
               SkipIfContainer(ref reader);
            }
         }
         else
         {
            if (!reader.Read())
            {
               break;
            }

            SkipIfContainer(ref reader);
         }
      }

      return new FlagScheduleWindow(starts, ends);
   }

   private static List<string> ReadStringList(ref Utf8JsonReader reader)
   {
      var list = new List<string>();

      if (reader.TokenType != JsonTokenType.StartArray)
      {
         SkipIfContainer(ref reader);
         return list;
      }

      while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
      {
         if (reader.TokenType == JsonTokenType.String)
         {
            var value = reader.GetString();

            if (value is not null)
            {
               list.Add(value);
            }
         }
         else
         {
            SkipIfContainer(ref reader);
         }
      }

      return list;
   }

   private static void SkipIfContainer(ref Utf8JsonReader reader)
   {
      if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
      {
         reader.Skip();
      }
   }
}
