namespace Beskar.FeatureFlags.Contracts.Tests;

internal sealed class TrimmingStringComparer : IEqualityComparer<string>
{
   public bool Equals(string? x, string? y)
      => string.Equals(x?.Trim(), y?.Trim(), StringComparison.OrdinalIgnoreCase);

   public int GetHashCode(string obj)
      => StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Trim());
}
