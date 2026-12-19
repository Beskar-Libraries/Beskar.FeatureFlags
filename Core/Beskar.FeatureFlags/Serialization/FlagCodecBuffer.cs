using System.Buffers;
using System.Text.Json;

namespace Beskar.FeatureFlags.Serialization;

internal sealed class FlagCodecBuffer : IDisposable
{
   private const int DefaultCapacity = 1024;
   private const int MaxRetainedCapacity = 128 * 1024;

   public ArrayBufferWriter<byte> Buffer { get; }

   public Utf8JsonWriter Writer { get; }

   public FlagCodecBuffer(bool indented = false)
   {
      Buffer = new ArrayBufferWriter<byte>(DefaultCapacity);
      Writer = new Utf8JsonWriter(Buffer, new JsonWriterOptions { Indented = indented });
   }

   public bool TryReset()
   {
      if (Buffer.Capacity > MaxRetainedCapacity)
      {
         Writer.Dispose();
         return false;
      }

      Buffer.ResetWrittenCount();
      Writer.Reset(Buffer);
      return true;
   }

   public void Reset()
   {
      Buffer.ResetWrittenCount();
      Writer.Reset(Buffer);
   }

   public void Dispose()
      => Writer.Dispose();
}
