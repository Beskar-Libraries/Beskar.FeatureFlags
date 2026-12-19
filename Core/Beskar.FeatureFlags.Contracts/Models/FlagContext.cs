namespace Beskar.FeatureFlags.Contracts.Models;

/// <summary>
/// Immutable evaluation context providing subject identity and attributes for targeting rules and deterministic bucketing.
/// </summary>
public sealed class FlagContext
{
   /// <summary>Shared empty context with no identity or attributes.</summary>
   public static FlagContext Empty { get; } = new();

   /// <summary>Primary user identifier (attribute key: <c>userId</c>).</summary>
   public string? UserId { get; init; }

   /// <summary>Tenant or organization identifier (attribute key: <c>tenantId</c>).</summary>
   public string? TenantId { get; init; }

   /// <summary>Deployment environment name such as <c>prod</c> or <c>staging</c> (attribute key: <c>env</c>).</summary>
   public string? Environment { get; init; }

   /// <summary>Geographic region or cluster zone (attribute key: <c>region</c>).</summary>
   public string? Region { get; init; }

   /// <summary>Client or service semantic version (attribute key: <c>version</c>).</summary>
   public string? AppVersion { get; init; }

   /// <summary>Optional session or request correlation key (attribute key: <c>sessionId</c>).</summary>
   public string? SessionId { get; init; }

   /// <summary>Optional additional key-value attributes evaluated by targeting rules.</summary>
   public IReadOnlyDictionary<string, string>? Attributes { get; init; }

   /// <summary>Creates a context targeting a specific user and optional tenant.</summary>
   public static FlagContext ForUser(string userId, string? tenantId = null)
      => new()
      {
         UserId = userId,
         TenantId = tenantId
      };

   /// <summary>Creates a context targeting a specific tenant.</summary>
   public static FlagContext ForTenant(string tenantId)
      => new()
      {
         TenantId = tenantId
      };

   /// <summary>Returns a copy of this context with an added or replaced custom attribute.</summary>
   public FlagContext WithAttribute(string key, string value)
   {
      ArgumentException.ThrowIfNullOrWhiteSpace(key);

      var updated = Attributes is not null
         ? new Dictionary<string, string>(Attributes, StringComparer.OrdinalIgnoreCase)
         : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

      updated[key] = value;

      return new()
      {
         UserId = UserId,
         TenantId = TenantId,
         Environment = Environment,
         Region = Region,
         AppVersion = AppVersion,
         SessionId = SessionId,
         Attributes = updated
      };
   }

   /// <summary>
   /// Resolves a well-known or custom attribute as a <see cref="ReadOnlySpan{Char}"/> without allocating.
   /// </summary>
   public bool TryGetAttribute(ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
   {
      if (name.Equals("userId", StringComparison.OrdinalIgnoreCase) && TryReturn(UserId, out value))
      {
         return true;
      }

      if (name.Equals("tenantId", StringComparison.OrdinalIgnoreCase) && TryReturn(TenantId, out value))
      {
         return true;
      }

      if ((name.Equals("env", StringComparison.OrdinalIgnoreCase)
            || name.Equals("environment", StringComparison.OrdinalIgnoreCase))
         && TryReturn(Environment, out value))
      {
         return true;
      }

      if (name.Equals("region", StringComparison.OrdinalIgnoreCase) && TryReturn(Region, out value))
      {
         return true;
      }

      if ((name.Equals("version", StringComparison.OrdinalIgnoreCase)
            || name.Equals("appVersion", StringComparison.OrdinalIgnoreCase))
         && TryReturn(AppVersion, out value))
      {
         return true;
      }

      if (name.Equals("sessionId", StringComparison.OrdinalIgnoreCase) && TryReturn(SessionId, out value))
      {
         return true;
      }

      if (Attributes is not null)
      {
         if (TryGetFromAttributes(name, out value))
         {
            return true;
         }

         if (name.Equals("env", StringComparison.OrdinalIgnoreCase)
            && TryGetFromAttributes("environment", out value))
         {
            return true;
         }

         if (name.Equals("environment", StringComparison.OrdinalIgnoreCase)
            && TryGetFromAttributes("env", out value))
         {
            return true;
         }

         if (name.Equals("version", StringComparison.OrdinalIgnoreCase)
            && TryGetFromAttributes("appVersion", out value))
         {
            return true;
         }

         if (name.Equals("appVersion", StringComparison.OrdinalIgnoreCase)
            && TryGetFromAttributes("version", out value))
         {
            return true;
         }
      }

      value = default;
      return false;
   }

   private bool TryGetFromAttributes(ReadOnlySpan<char> name, out ReadOnlySpan<char> value)
   {
      if (Attributes is Dictionary<string, string> dict)
      {
         if (dict.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup))
         {
            if (lookup.TryGetValue(name, out var matched) && matched is not null)
            {
               value = matched.AsSpan();
               return true;
            }

            value = default;
            return false;
         }

         if (dict.TryGetValue(name.ToString(), out var fallbackMatched) && fallbackMatched is not null)
         {
            value = fallbackMatched.AsSpan();
            return true;
         }

         value = default;
         return false;
      }

      if (Attributes!.TryGetValue(name.ToString(), out var customMatched) && customMatched is not null)
      {
         value = customMatched.AsSpan();
         return true;
      }

      value = default;
      return false;
   }

   /// <summary>Resolves the primary bucketing key for the requested attribute name, falling back across standard subject keys.</summary>
   public ReadOnlySpan<char> ResolveBucketKey(ReadOnlySpan<char> preferredAttribute)
   {
      if (!preferredAttribute.IsEmpty && TryGetAttribute(preferredAttribute, out var direct) && !direct.IsEmpty)
      {
         return direct;
      }

      if (!string.IsNullOrEmpty(UserId))
      {
         return UserId.AsSpan();
      }

      if (!string.IsNullOrEmpty(TenantId))
      {
         return TenantId.AsSpan();
      }

      if (!string.IsNullOrEmpty(SessionId))
      {
         return SessionId.AsSpan();
      }

      return default;
   }

   private static bool TryReturn(string? candidate, out ReadOnlySpan<char> value)
   {
      if (!string.IsNullOrEmpty(candidate))
      {
         value = candidate.AsSpan();
         return true;
      }

      value = default;
      return false;
   }
}
