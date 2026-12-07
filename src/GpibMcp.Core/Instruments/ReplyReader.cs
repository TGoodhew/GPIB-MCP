using System;
using System.IO;

namespace GpibMcp.Instruments
{
    /// <summary>
    /// Reads a whole text reply, however many reads it takes. A transport's single read returns after one
    /// buffer when a reply is longer - NI-VISA's ReadString() stopped at about 1 KB of a 5.5 KB trace - and
    /// the rest stayed in the instrument's output buffer, where the next command met it as -410 "Query
    /// INTERRUPTED" (#141). So the transport reads in chunks until it reports the reply has ended.
    /// </summary>
    public static class ReplyReader
    {
        /// <summary>Bytes asked for per read.</summary>
        public const int ChunkBytes = 64 * 1024;

        /// <summary>
        /// Bytes asked for by the first read of a text reply, the one that waits for the instrument to answer. A Rigol
        /// DS1000Z sent a read of 1 KB or more for a query it has no answer to (an unknown command) holds that read
        /// for the whole timeout, and its LAN link then stops answering anything; a read of 256 or 512 bytes fails at once
        /// and leaves the link working (#186). Once a reply has started, the rest is read in <see cref="ChunkBytes"/>.
        /// </summary>
        public const int FirstChunkBytes = 256;

        /// <summary>Longest text reply kept; anything longer is an error (and its remainder is discarded).</summary>
        public const long MaxReplyBytes = 16L * 1024 * 1024;

        /// <summary>
        /// One read of up to <paramref name="count"/> bytes. <paramref name="more"/> is true when the read stopped
        /// only because it filled - the reply goes on - and false when the reply ended (END/EOI or the
        /// termination character).
        /// </summary>
        public delegate byte[] ReadChunk(int count, out bool more);

        /// <summary>
        /// Reads until the reply ends. A reply longer than <paramref name="maxBytes"/> throws
        /// <see cref="ReplyTooLongException"/> after its remainder has been read and discarded, so the
        /// instrument is left with nothing pending. <paramref name="firstChunkBytes"/>, when given, is the size
        /// of the first read (see <see cref="FirstChunkBytes"/>); every later read asks for <paramref name="chunkBytes"/>.
        /// </summary>
        public static byte[] ReadToEnd(ReadChunk read, long maxBytes = MaxReplyBytes, int chunkBytes = ChunkBytes,
                                       int firstChunkBytes = 0)
        {
            using (var reply = new MemoryStream())
            {
                bool more;
                int ask = firstChunkBytes > 0 ? Math.Min(firstChunkBytes, chunkBytes) : chunkBytes;
                do
                {
                    byte[] chunk = read(ask, out more) ?? Array.Empty<byte>();
                    ask = chunkBytes;
                    reply.Write(chunk, 0, chunk.Length);
                    if (chunk.Length == 0) break;   // nothing arrived: never spin

                    // Over the limit - including when the last chunk crosses it and the reply then ends: keep
                    // only up to the limit, count the overflow as discarded, and drain anything still to come.
                    if (reply.Length > maxBytes || (more && reply.Length == maxBytes))
                    {
                        long discarded = reply.Length - maxBytes;
                        while (more && discarded < maxBytes)
                        {
                            int n = (read(chunkBytes, out more) ?? Array.Empty<byte>()).Length;
                            if (n == 0) break;
                            discarded += n;
                        }
                        throw new ReplyTooLongException(maxBytes, discarded, more);
                    }
                } while (more);
                return reply.ToArray();
            }
        }
    }

    /// <summary>A text reply longer than <see cref="ReplyReader.MaxReplyBytes"/>.</summary>
    public sealed class ReplyTooLongException : IOException
    {
        public ReplyTooLongException(long kept, long discarded, bool stillMore)
            : base("The reply was longer than " + (kept / (1024 * 1024)) + " MB, so it was not returned. The rest (" +
                   discarded + " more bytes) was read and discarded" +
                   (stillMore
                       ? ", but still more remained: the instrument may need a device clear before its next command " +
                         "(on HP 8560-series analyzers a device clear also presets the instrument)."
                       : ", so nothing is left waiting on the instrument.") +
                   " Ask for less data, or read it as a binary block.")
        {
            Kept = kept;
            Discarded = discarded;
        }

        public long Kept { get; }
        public long Discarded { get; }
    }
}
