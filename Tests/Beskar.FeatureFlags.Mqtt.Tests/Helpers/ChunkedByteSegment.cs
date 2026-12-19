using System.Buffers;

namespace Beskar.FeatureFlags.Mqtt.Tests.Helpers;

internal sealed class ChunkedByteSegment : ReadOnlySequenceSegment<byte>
{
   private ChunkedByteSegment(ReadOnlyMemory<byte> memory)
   {
      Memory = memory;
   }

   public static ReadOnlySequence<byte> CreateSequence(byte[] data, int chunkSize)
   {
      if (data.Length == 0 || chunkSize <= 0 || chunkSize >= data.Length)
      {
         return new ReadOnlySequence<byte>(data);
      }

      var first = new ChunkedByteSegment(data.AsMemory(0, chunkSize));
      var current = first;
      var offset = chunkSize;

      while (offset < data.Length)
      {
         var len = Math.Min(chunkSize, data.Length - offset);
         var next = new ChunkedByteSegment(data.AsMemory(offset, len))
         {
            RunningIndex = current.RunningIndex + current.Memory.Length
         };

         current.Next = next;
         current = next;
         offset += len;
      }

      return new ReadOnlySequence<byte>(first, 0, current, current.Memory.Length);
   }
}
