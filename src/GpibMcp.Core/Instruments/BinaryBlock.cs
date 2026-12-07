using System;
using System.IO;
using System.Linq;
using System.Text;

namespace GpibMcp.Instruments
{
    /// <summary>How a binary reply is framed.</summary>
    public enum BlockFormat
    {
        /// <summary>An IEEE 488.2 arbitrary block: <c>#&lt;n&gt;&lt;n digits of length&gt;&lt;bytes&gt;</c>, or <c>#0&lt;bytes&gt;</c> to END.</summary>
        Ieee4882,

        /// <summary>Unframed bytes, read until the instrument ends its message.</summary>
        Raw
    }

    /// <summary>
    /// How long a binary read may take, and what the model allows when it fails. One stuck read holds the bus,
    /// and every call behind it, for as long as it waits - and a client that gives up on the call doesn't stop it.
    /// </summary>
    public sealed class BinaryReadOptions
    {
        /// <summary>Default wait for the first byte. Long enough for a model that hasn't been timed.</summary>
        public const int DefaultFirstReplyMs = 10000;

        /// <summary>Default limit on the whole call: Claude Desktop's direct route cuts a call off at about 30 s.</summary>
        public const int DefaultTotalMs = 25000;

        /// <summary>Longest limit allowed: its link to a remote PC cuts a call off at 60 s.</summary>
        public const int MaxTotalMs = 55000;

        /// <summary>
        /// How long to wait for the first byte; the caller's longer timeout applies once it has arrived. An
        /// instrument that rejected the command never sends one. This is the check that a reply is coming:
        /// asking anything else first would interrupt the query (-410), and MAV doesn't mean the same on every
        /// instrument. A driver rounds this up to its next step: over a GPIB-ENET/1000, 3000 waits about 4 s
        /// and 5000 to 10000 about 17 s.
        /// </summary>
        public int FirstReplyMs { get; set; } = DefaultFirstReplyMs;

        /// <summary>Limit on the whole call, reading and recovering from a failure.</summary>
        public int TotalMs { get; set; } = DefaultTotalMs;

        /// <summary>The model's error-queue commands, read after a failure when it has them.</summary>
        public IdentitySpec Identity { get; set; }

        /// <summary>The model's terminators, for reading its error queue.</summary>
        public IoSpec ErrorIo { get; set; }

        /// <summary>See <see cref="InstrumentDefinition.DeviceClearSafe"/>.</summary>
        public bool DeviceClearSafe { get; set; }
    }

    /// <summary>A binary reply: the payload, and the header that framed it.</summary>
    public sealed class BinaryBlockResult
    {
        public BinaryBlockResult(byte[] payload, string header, long? declaredLength, byte[] strayBytes = null)
        {
            Payload = payload;
            Header = header;
            DeclaredLength = declaredLength;
            StrayBytes = strayBytes ?? Array.Empty<byte>();
        }

        /// <summary>The bytes, without the header or the trailing terminator.</summary>
        public byte[] Payload { get; }

        /// <summary>The framing as received, e.g. "#540200" or "#0"; null for raw.</summary>
        public string Header { get; }

        /// <summary>The length the header declared; null for "#0" or raw.</summary>
        public long? DeclaredLength { get; }

        /// <summary>
        /// Bytes other than the terminator that the instrument sent after the declared length before ending its
        /// message, and that were discarded: a Rigol DS1000Z sends "0;" or ";0" after its screen image (#181). Empty
        /// for a block that ended as it should.
        /// </summary>
        public byte[] StrayBytes { get; }
    }

    /// <summary>
    /// Reads a binary reply - an instrument's screen image, a waveform record - as bytes, never as text
    /// (#139). The header is parsed as it arrives, exactly the declared length is read over as many reads as
    /// it takes (binary data can contain 0x0A, so the termination character plays no part), and the
    /// trailing terminator is consumed. The name an instrument puts before its reply when its headers are on
    /// (":DISP:DATA #515766...") is skipped, so a capture doesn't depend on that setting or have to change it. A
    /// malformed or short block throws <see cref="BinaryBlockException"/> saying what did arrive.
    /// </summary>
    public static class BinaryBlock
    {
        /// <summary>Bytes asked for per payload read.</summary>
        public const int ChunkBytes = 64 * 1024;

        /// <summary>Largest block accepted (a screen image is well under this).</summary>
        public const long MaxBytes = 64L * 1024 * 1024;

        /// <summary>Most whitespace skipped before the '#'.</summary>
        private const int MaxLeadingWhitespace = 16;

        /// <summary>Longest reply name skipped before the '#': well past ":DISPLAY:DATA" in long form.</summary>
        private const int MaxReplyName = 64;

        /// <summary>
        /// Most bytes accepted after a definite-length block before its message ends: the terminator, and a few
        /// stray bytes some instruments add before it (#181). More than this means the declared length was wrong.
        /// </summary>
        public const int MaxTrailingBytes = 16;

        /// <summary>
        /// Reads one binary reply through <paramref name="read"/> (see <see cref="ReplyReader.ReadChunk"/>).
        /// <paramref name="timedOut"/> says whether the last read stopped because the instrument fell silent
        /// rather than ending its message: a reply cut off that way is an error, never a short payload.
        /// </summary>
        public static BinaryBlockResult Read(ReplyReader.ReadChunk read, BlockFormat format, long maxBytes = MaxBytes,
                                             Func<bool> timedOut = null)
        {
            Func<bool> silent = timedOut ?? (() => false);

            if (format == BlockFormat.Raw)
            {
                // One byte first, as for a block: the caller's first read is its short wait for a reply, and a
                // larger one would fail a slow transfer that hadn't filled the buffer in that time.
                bool rest;
                byte[] first = read(1, out rest) ?? Array.Empty<byte>();
                byte[] others = rest && first.Length > 0 ? ReplyReader.ReadToEnd(read, maxBytes - 1, ChunkBytes) : Array.Empty<byte>();
                byte[] raw = first.Concat(others).ToArray();
                if (silent()) throw Malformed(TimedOutWhy, new MemoryStream(), raw.Length, null, raw);
                return new BinaryBlockResult(raw, null, null);
            }

            var seen = new MemoryStream();   // everything read, for the error report
            bool more = true;

            // '#', after any leading whitespace and the reply's name, if the instrument sends one. Only a single
            // word is skipped, so text that merely starts like one is still reported as not being a block.
            byte b = FirstAfterWhitespace(read, seen, ref more, silent);
            if (StartsReplyName(b))
            {
                int name = 0;
                while (IsInReplyName(b))
                {
                    if (++name > MaxReplyName) throw Malformed(NotABlock, seen, 0, null);
                    b = ReadByte(read, seen, ref more, "the block header", silent);
                }
                if (IsWhitespace(b)) b = FirstAfterWhitespace(read, seen, ref more, silent);
            }
            if (b != (byte)'#')
                throw Malformed(NotABlock, seen, 0, null);

            byte digit = ReadByte(read, seen, ref more, "the block header", silent);
            if (digit < (byte)'0' || digit > (byte)'9')
                throw Malformed("the block header '#' isn't followed by a digit", seen, 0, null);
            int n = digit - (byte)'0';

            if (n == 0)
            {
                // Indefinite length: everything to END, less the terminating newline.
                byte[] rest = more ? ReplyReader.ReadToEnd(read, maxBytes, ChunkBytes) : Array.Empty<byte>();
                if (silent()) throw Malformed(TimedOutWhy, seen, rest.Length, null, rest);
                int end = rest.Length;
                if (end > 0 && rest[end - 1] == (byte)'\n') end--;
                if (end > 0 && rest[end - 1] == (byte)'\r') end--;
                return new BinaryBlockResult(rest.Take(end).ToArray(), "#0", null);
            }

            long length = 0;
            for (int i = 0; i < n; i++)
            {
                byte d = ReadByte(read, seen, ref more, "the block length", silent);
                if (d < (byte)'0' || d > (byte)'9')
                    throw Malformed("the block length isn't " + n + " digits", seen, 0, null);
                length = length * 10 + (d - (byte)'0');
            }
            string header = "#" + n + length.ToString().PadLeft(n, '0');
            if (length > maxBytes)
                throw Malformed("the block declares " + length + " bytes, more than the " + maxBytes + " accepted", seen, 0, length);

            var payload = new byte[length];
            long got = 0;
            while (got < length)
            {
                if (!more) throw Malformed(silent() ? TimedOutWhy : "the instrument ended its message early", seen, got, length, payload);
                byte[] chunk = read((int)Math.Min(ChunkBytes, length - got), out more) ?? Array.Empty<byte>();
                if (chunk.Length == 0) throw Malformed(silent() ? TimedOutWhy : "the read returned nothing", seen, got, length, payload);
                Array.Copy(chunk, 0, payload, got, Math.Min(chunk.Length, length - got));
                got += chunk.Length;
            }

            // What follows the block, up to the end of the message, so nothing is left for the next command:
            // its terminator (LF, or CR LF, usually with END), and on some instruments a few stray bytes before
            // it. A Rigol DS1000Z sends "0;" or ";0\n" after a :DISP:DATA? image whose length is right (#181),
            // so a short run that ends the message is discarded and the payload kept. A longer one means the
            // declared length was wrong: reported, and the caller drains the rest. Nothing is read once the
            // message has ended: that read could only time out, and on the DS1000Z it left the LAN link answering
            // nothing. A timeout here is accepted: the whole declared payload has arrived.
            var after = new MemoryStream();
            while (more)
            {
                byte[] tail = read((int)(MaxTrailingBytes + 1 - after.Length), out more) ?? Array.Empty<byte>();
                if (tail.Length == 0) break;
                after.Write(tail, 0, tail.Length);
                if (after.Length > MaxTrailingBytes)
                    throw Malformed("more than " + MaxTrailingBytes + " bytes followed the " + length + " bytes the header declared (" +
                                    Hex(after.ToArray().Take(16).ToArray()) + "), so the declared length is wrong", seen, got, length, payload);
            }

            return new BinaryBlockResult(payload, header, length, WithoutTerminator(after.ToArray()));
        }

        private const string NotABlock = "the reply doesn't start with an IEEE 488.2 block header '#'";

        private const string TimedOutWhy = "the read timed out before the instrument ended its message, so the reply is incomplete";

        private static byte ReadByte(ReplyReader.ReadChunk read, MemoryStream seen, ref bool more, string what, Func<bool> silent)
        {
            if (!more) throw Malformed(silent() ? TimedOutWhy : "the reply ended inside " + what, seen, 0, null);
            byte[] one = read(1, out more) ?? Array.Empty<byte>();
            if (one.Length == 0) throw Malformed(silent() ? TimedOutWhy : "the reply ended inside " + what, seen, 0, null);
            seen.WriteByte(one[0]);
            return one[0];
        }

        private static byte FirstAfterWhitespace(ReplyReader.ReadChunk read, MemoryStream seen, ref bool more, Func<bool> silent)
        {
            for (int skipped = 0; ; skipped++)
            {
                byte b = ReadByte(read, seen, ref more, "the block header", silent);
                if (!IsWhitespace(b)) return b;
                if (skipped >= MaxLeadingWhitespace) throw Malformed("no '#' block header", seen, 0, null);
            }
        }

        /// <summary>What followed a block, less its terminator: the CR and LF at the end.</summary>
        private static byte[] WithoutTerminator(byte[] after)
        {
            int end = after.Length;
            while (end > 0 && (after[end - 1] == (byte)'\n' || after[end - 1] == (byte)'\r')) end--;
            return after.Take(end).ToArray();
        }

        private static bool IsWhitespace(byte b) => b == (byte)' ' || b == (byte)'\t' || b == (byte)'\r' || b == (byte)'\n';

        private static bool IsLetter(byte b) => (b >= (byte)'A' && b <= (byte)'Z') || (b >= (byte)'a' && b <= (byte)'z');

        private static bool StartsReplyName(byte b) => b == (byte)':' || IsLetter(b);

        private static bool IsInReplyName(byte b) => StartsReplyName(b) || (b >= (byte)'0' && b <= (byte)'9') || b == (byte)'_';

        private static BinaryBlockException Malformed(string why, MemoryStream seen, long got, long? expected, byte[] payload = null)
        {
            byte[] head = seen.ToArray();
            byte[] first = payload != null && got > 0 ? payload.Take((int)Math.Min(16, got)).ToArray() : head.Take(16).ToArray();
            return new BinaryBlockException(why, Printable(head), Hex(first), got, expected);
        }

        /// <summary>Bytes as hex, "47 49 46 38".</summary>
        public static string Hex(byte[] bytes) => string.Join(" ", (bytes ?? new byte[0]).Select(x => x.ToString("X2")));

        /// <summary>Bytes as text, with anything unprintable as '.'.</summary>
        public static string Printable(byte[] bytes) =>
            new string(bytes.Select(x => x >= 0x20 && x < 0x7F ? (char)x : '.').ToArray());
    }

    /// <summary>A binary reply that wasn't the block it should have been, with what arrived.</summary>
    public sealed class BinaryBlockException : IOException
    {
        public BinaryBlockException(string why, string header, string firstBytesHex, long bytesRead, long? bytesExpected)
            : base("Binary block read failed: " + why + ". Header received: '" + header + "'; first bytes: " +
                   (firstBytesHex.Length > 0 ? firstBytesHex : "(none)") + "; payload bytes read: " + bytesRead +
                   (bytesExpected.HasValue ? " of " + bytesExpected.Value + " expected" : "") + ".")
        {
            Reason = why;
            Header = header;
            FirstBytesHex = firstBytesHex;
            BytesRead = bytesRead;
            BytesExpected = bytesExpected;
        }

        /// <summary>Why the reply wasn't the block it should have been, e.g. "the instrument ended its message early".</summary>
        public string Reason { get; }
        public string Header { get; }
        public string FirstBytesHex { get; }
        public long BytesRead { get; }
        public long? BytesExpected { get; }
    }
}
