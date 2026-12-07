using System;
using System.Collections.Generic;
using GpibMcp.Instruments;

namespace GpibMcp.Tests
{
    /// <summary>
    /// In-memory <see cref="IInstrumentManager"/> for tests. Records calls and returns
    /// canned data so tool behaviour can be verified without any instrument attached.
    /// </summary>
    internal sealed class FakeInstrumentManager : IInstrumentManager
    {
        public readonly List<string> ResourceList = new List<string>();
        public readonly Dictionary<string, string> QueryResponses =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> Writes = new List<string>();
        public readonly List<string> Reads = new List<string>();
        public readonly List<string> Clears = new List<string>();
        public readonly List<string> Closes = new List<string>();
        public readonly List<string> OpenSessions = new List<string>();

        /// <summary>Optional error injected by tests; when set, <see cref="Query"/> throws it.</summary>
        public Exception QueryError;

        /// <summary>The <see cref="IoSpec"/> passed to the most recent Query/Read/Write (null if the timeout overload was used).</summary>
        public IoSpec LastIo;

        private readonly CommandHistory _history = new CommandHistory();
        private GpibOperationException _lastError;

        /// <summary>Backend capabilities reported to tools; defaults to a fully-capable backend.</summary>
        public TransportCapabilities Capabilities { get; set; } =
            new TransportCapabilities("Fake", discovery: true, serialPoll: true, serviceRequest: true,
                                      deviceClear: true, returnToLocal: true, nativeAddressing: true);

        public readonly List<string> NativeQueries = new List<string>();

        public string NativeQuery(int board, byte primaryAddress, byte secondaryAddress, string command)
        {
            NativeQueries.Add(board + ":" + primaryAddress + ":" + secondaryAddress + "|" + command);
            return "NATIVE:" + command;
        }

        public IList<string> ListResources(string filter) => new List<string>(ResourceList);

        public string Query(string resource, string command, int timeoutMs) =>
            Query(resource, command, new IoSpec(timeoutMs));

        /// <summary>Every query sent, in order (trimmed).</summary>
        public readonly List<string> Queries = new List<string>();

        /// <summary>Queries that fail as an instrument that doesn't answer them would (e.g. *IDN? on an 8563E).</summary>
        public readonly HashSet<string> UnansweredQueries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Successive replies for a query (e.g. an error queue: "112", then "0"); falls back to <see cref="QueryResponses"/> when used up.</summary>
        public readonly Dictionary<string, Queue<string>> QueryReplySequences =
            new Dictionary<string, Queue<string>>(StringComparer.OrdinalIgnoreCase);

        public string Query(string resource, string command, IoSpec io)
        {
            LastIo = io;
            if (QueryError != null)
            {
                if (QueryError is GpibOperationException gex) RecordError(gex);
                throw QueryError;
            }
            string key = (command ?? string.Empty).Trim();
            Queries.Add(key);
            _history.Record(resource, CommandDirection.Sent, command ?? string.Empty);
            if (UnansweredQueries.Contains(key)) throw new TimeoutException("VI_ERROR_TMO: no response to " + key);
            string response = QueryReplySequences.TryGetValue(key, out var sequence) && sequence.Count > 0 ? sequence.Dequeue()
                : QueryResponses.TryGetValue(key, out var canned) ? canned : "RESPONSE:" + key;
            _history.Record(resource, CommandDirection.Received, response);
            return response;
        }

        public void Write(string resource, string command, int timeoutMs) =>
            Write(resource, command, new IoSpec(timeoutMs));

        public void Write(string resource, string command, IoSpec io)
        {
            LastIo = io;
            Writes.Add(resource + "|" + command);
            _history.Record(resource, CommandDirection.Sent, command ?? string.Empty);
        }

        /// <summary>Captures the exact bytes written verbatim (#70), keyed by resource, for round-trip assertions.</summary>
        public readonly List<(string Resource, byte[] Data)> RawWrites = new List<(string, byte[])>();

        public void WriteRaw(string resource, byte[] data, int timeoutMs)
        {
            RawWrites.Add((resource, data));
            _history.Record(resource, CommandDirection.Sent, "<raw " + (data?.Length ?? 0) + " bytes>");
        }

        /// <summary>The chunk size requested on the last streamed write (for asserting it was passed through).</summary>
        public int LastStreamChunkBytes = -1;

        public int WriteRawStreamed(string resource, byte[] data, RawWriteOptions options)
        {
            // Stand-in: record the FULL payload verbatim (the chunking is the real manager's concern, exercised
            // via RawStreamWriter's own tests). Captures the requested chunk size for pass-through assertions.
            RawWrites.Add((resource, data));
            LastStreamChunkBytes = options?.ChunkBytes ?? -1;
            _history.Record(resource, CommandDirection.Sent, "<raw " + (data?.Length ?? 0) + " bytes, streamed>");
            int chunk = options == null || options.ChunkBytes <= 0 ? Math.Max(1, data?.Length ?? 0) : options.ChunkBytes;
            return data == null || data.Length == 0 ? 0 : (data.Length + chunk - 1) / chunk;
        }

        public string Read(string resource, int timeoutMs) =>
            Read(resource, new IoSpec(timeoutMs));

        public string Read(string resource, IoSpec io)
        {
            LastIo = io;
            Reads.Add(resource);
            string response = "READ:" + resource;
            _history.Record(resource, CommandDirection.Received, response);
            return response;
        }

        public IReadOnlyList<CommandHistoryEntry> RecentCommands(string resource, int max) =>
            _history.Snapshot(resource, max);

        public void RecordError(GpibOperationException error) { if (error != null) _lastError = error; }

        public GpibOperationException LastError(string resource) => _lastError;

        /// <summary>Canned status byte returned by <see cref="SerialPoll"/>.</summary>
        public int StatusByteValue;
        public readonly List<string> SerialPolls = new List<string>();

        /// <summary>Canned SRQ wait result.</summary>
        public SrqWaitResult SrqResult = new SrqWaitResult(true, 5);
        public readonly List<string> SrqWaits = new List<string>();

        public int SerialPoll(string resource) { SerialPolls.Add(resource); return StatusByteValue; }

        public SrqWaitResult WaitForSrq(string resource, int timeoutMs)
        {
            SrqWaits.Add(resource + "|" + timeoutMs);
            return SrqResult;
        }

        public string Clear(string resource, int timeoutMs) { Clears.Add(resource); return null; }

        /// <summary>Resources returned to local, in order (#140).</summary>
        public readonly List<string> Locals = new List<string>();

        /// <summary>When set, <see cref="ReturnToLocal"/> reports the interface as having no remote/local control.</summary>
        public bool LocalUnsupported;

        public string ReturnToLocal(string resource, int timeoutMs)
        {
            if (LocalUnsupported) throw new NotSupportedException(resource + " has no remote/local control.");
            Locals.Add(resource);
            return "GPIB Go To Local (GTL)";
        }

        public IList<string> ListOpen() => new List<string>(OpenSessions);

        public bool Close(string resource)
        {
            Closes.Add(resource);
            return OpenSessions.Remove(resource);
        }

        /// <summary>Canned HP-GL returned by <see cref="CaptureScreen"/> (a small valid plot, &gt;128 bytes).</summary>
        public string CaptureHpgl =
            "IN;SP1;PU0,0;PD10000,0;PD10000,7000;PD0,7000;PD0,0;" +
            "SP2;PU500,500;PD9500,6500;PU2000,2000;PD8000,5000;" +
            "SP1;PU500,6700;LBSCREEN" + ((char)3) + ";PU0,0;SP0;";

        /// <summary>Canned PCL returned by <see cref="CaptureScreen"/> in printer-stream mode (a 64x48 raster).</summary>
        public string CapturePcl = BuildCannedPcl();

        public readonly List<string> Captures = new List<string>();

        public CaptureResult CaptureScreen(string resource, string preRoll, string plotCommand, CaptureOptions options)
        {
            Captures.Add(resource + "|" + preRoll + "|" + plotCommand);
            if (options != null && options.Mode == CaptureMode.PrinterStream)
                return new CaptureResult(CapturePcl, CapturePcl.Length, 0, CaptureCompletion.EndMarker);
            return new CaptureResult(CaptureHpgl, CaptureHpgl.Length, 0, CaptureCompletion.PenUp);
        }

        private static string BuildCannedPcl()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append((char)0x1B).Append("*t75R");   // resolution
            sb.Append((char)0x1B).Append("*r1A");    // start raster
            sb.Append((char)0x1B).Append("*r64S");   // width 64 px
            for (int i = 0; i < 48; i++)
            {
                sb.Append((char)0x1B).Append("*b0m8W");
                // Unencoded 8-bit raster: a NUL (0x00) and a high byte (0xAA) per row - the exact bytes a
                // text/JSON boundary would truncate-at-NUL or mangle, so a byte-for-byte round-trip proves
                // the binary PCL path (#71).
                for (int k = 0; k < 8; k++) sb.Append((char)(k == 0 ? 0x00 : 0xAA));
            }
            sb.Append((char)0x1B).Append("*rC");     // end raster
            sb.Append((char)0x1B).Append("E");       // reset
            return sb.ToString();
        }

        /// <summary>Commands passed to <see cref="QueryBlock"/> (resource|command).</summary>
        public readonly List<string> BlockQueries = new List<string>();

        /// <summary>Canned IEEE 488.2 block returned by <see cref="QueryBlock"/> (a #-framed PNG image).</summary>
        public byte[] BlockResponse = BuildCannedImageBlock();

        public byte[] QueryBlock(string resource, string command, int timeoutMs)
        {
            BlockQueries.Add(resource + "|" + command);
            return BlockResponse;
        }

        /// <summary>The options passed to the most recent <see cref="QueryBinary"/>.</summary>
        public BinaryReadOptions LastBinaryOptions;

        /// <summary>Commands passed to <see cref="QueryBinary"/> (resource|command|format).</summary>
        public readonly List<string> BinaryQueries = new List<string>();

        /// <summary>The bytes <see cref="QueryBinary"/> reads, framed as the instrument sends them; defaults to <see cref="BlockResponse"/>.</summary>
        public byte[] BinaryResponse;

        /// <summary>Reads <see cref="BinaryResponse"/> through the real block reader, 100 bytes a read.</summary>
        public BinaryBlockResult QueryBinary(string resource, string command, int timeoutMs, BlockFormat format,
                                             BinaryReadOptions options = null)
        {
            LastBinaryOptions = options;
            BinaryQueries.Add(resource + "|" + command + "|" + format);
            BlockQueries.Add(resource + "|" + command);
            byte[] source = BinaryResponse ?? BlockResponse;
            int at = 0;
            return BinaryBlock.Read((int count, out bool more) =>
            {
                int n = System.Math.Min(System.Math.Min(count, 100), source.Length - at);
                var chunk = new byte[n];
                System.Array.Copy(source, at, chunk, 0, n);
                at += n;
                more = at < source.Length;
                return chunk;
            }, format);
        }

        /// <summary>Commands passed to <see cref="CaptureRecordStream"/> (resource|preRoll|command).</summary>
        public readonly List<string> RecordCaptures = new List<string>();

        public CaptureResult CaptureRecordStream(string resource, string preRoll, string command, CaptureOptions options)
        {
            RecordCaptures.Add(resource + "|" + preRoll + "|" + command);
            // Assemble a small multi-record HP-GL plot, as OUTPPLOT would deliver it.
            return new CaptureResult(CaptureHpgl, CaptureHpgl.Length, 0, CaptureCompletion.Inactivity);
        }

        /// <summary>Wraps a tiny valid PNG in an IEEE 488.2 definite-length block: <c>#&lt;n&gt;&lt;len&gt;&lt;png&gt;\n</c>.</summary>
        private static byte[] BuildCannedImageBlock()
        {
            // A minimal valid 1x1 PNG (decodable by System.Drawing).
            byte[] png = System.Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAC0lEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
            string len = png.Length.ToString();
            string header = "#" + len.Length + len;                 // e.g. "#270"
            byte[] head = System.Text.Encoding.ASCII.GetBytes(header);
            var block = new byte[head.Length + png.Length + 1];
            System.Array.Copy(head, 0, block, 0, head.Length);
            System.Array.Copy(png, 0, block, head.Length, png.Length);
            block[block.Length - 1] = (byte)'\n';                   // trailing newline some instruments add
            return block;
        }
    }
}
