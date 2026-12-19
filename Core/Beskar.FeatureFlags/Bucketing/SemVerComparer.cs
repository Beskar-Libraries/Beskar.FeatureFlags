using System.Globalization;

namespace Beskar.FeatureFlags.Bucketing;

/// <summary>
/// Allocation-free span-based Semantic Versioning 2.0 comparator supporting <c>major.minor.patch[-prerelease]</c>.
/// </summary>
public static class SemVerComparer
{
   /// <summary>Attempts to compare two semantic version spans.</summary>
   public static bool TryCompare(ReadOnlySpan<char> left, ReadOnlySpan<char> right, out int comparison)
   {
      if (!TryParse(left, out var lMajor, out var lMinor, out var lPatch, out var lPre)
         || !TryParse(right, out var rMajor, out var rMinor, out var rPatch, out var rPre))
      {
         comparison = 0;
         return false;
      }

      comparison = lMajor.CompareTo(rMajor);

      if (comparison != 0)
      {
         return true;
      }

      comparison = lMinor.CompareTo(rMinor);

      if (comparison != 0)
      {
         return true;
      }

      comparison = lPatch.CompareTo(rPatch);

      if (comparison != 0)
      {
         return true;
      }

      if (lPre.IsEmpty && rPre.IsEmpty)
      {
         comparison = 0;
         return true;
      }

      if (lPre.IsEmpty)
      {
         comparison = 1;
         return true;
      }

      if (rPre.IsEmpty)
      {
         comparison = -1;
         return true;
      }

      comparison = lPre.CompareTo(rPre, StringComparison.Ordinal);
      return true;
   }

   private static bool TryParse(
      ReadOnlySpan<char> input,
      out int major,
      out int minor,
      out int patch,
      out ReadOnlySpan<char> prerelease)
   {
      major = 0;
      minor = 0;
      patch = 0;
      prerelease = default;

      var span = input.Trim();

      if (span.IsEmpty)
      {
         return false;
      }

      if (span[0] is 'v' or 'V')
      {
         span = span[1..];
      }

      var buildIdx = span.IndexOf('+');

      if (buildIdx >= 0)
      {
         span = span[..buildIdx];
      }

      var dashIdx = span.IndexOf('-');

      if (dashIdx >= 0)
      {
         prerelease = span[(dashIdx + 1)..];
         span = span[..dashIdx];
      }

      var firstDot = span.IndexOf('.');

      if (firstDot <= 0)
      {
         return int.TryParse(span, NumberStyles.None, CultureInfo.InvariantCulture, out major);
      }

      if (!int.TryParse(span[..firstDot], NumberStyles.None, CultureInfo.InvariantCulture, out major))
      {
         return false;
      }

      var remainder = span[(firstDot + 1)..];
      var secondDot = remainder.IndexOf('.');

      if (secondDot < 0)
      {
         return int.TryParse(remainder, NumberStyles.None, CultureInfo.InvariantCulture, out minor);
      }

      if (!int.TryParse(remainder[..secondDot], NumberStyles.None, CultureInfo.InvariantCulture, out minor))
      {
         return false;
      }

      return int.TryParse(remainder[(secondDot + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out patch);
   }
}
