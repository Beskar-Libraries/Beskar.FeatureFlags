using System.Collections;

namespace Beskar.FeatureFlags.Contracts.Tests;

internal sealed class CustomReadOnlyAttributes(params (string Key, string Value)[] pairs)
   : IReadOnlyDictionary<string, string>
{
   private readonly Dictionary<string, string> _inner = pairs.ToDictionary(static p => p.Key, static p => p.Value, StringComparer.OrdinalIgnoreCase);

   public string this[string key] => _inner[key];

   public IEnumerable<string> Keys => _inner.Keys;

   public IEnumerable<string> Values => _inner.Values;

   public int Count => _inner.Count;

   public bool ContainsKey(string key) => _inner.ContainsKey(key);

   public bool TryGetValue(string key, out string value) => _inner.TryGetValue(key, out value!);

   public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _inner.GetEnumerator();

   IEnumerator IEnumerable.GetEnumerator() => _inner.GetEnumerator();
}
