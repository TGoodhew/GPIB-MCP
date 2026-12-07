using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using GpibMcp.Diagnostics;
using Ivi.Visa;
using NationalInstruments.Visa;
using NationalInstruments.NI4882;

namespace GpibMcp.Instruments
{
    /// <summary>
    /// The default <see cref="IGpibTransport"/>: NI-VISA.NET for message-based I/O (GPIB, USB-TMC,
    /// TCPIP/LXI, serial) plus NI-488.2 for native board/primary/secondary addressing. This is the
    /// only place that touches the NI driver assemblies; everything above it is backend-neutral so a
    /// different adapter (Prologix, AR488, ...) can be dropped in by implementing the interface (#22).
    ///
    /// Methods are called by <see cref="InstrumentManager"/> under its single lock, so this type does
    /// not lock internally.
    /// </summary>
    public sealed class NiVisaTransport : IGpibTransport, INativeGpib, IReportsSessionChanges
    {
        public event Action<string, string> SessionChanged;

        /// <summary>1:1 byte-to-char encoding (Latin-1) for lossless string/byte conversion.</summary>
        private static readonly Encoding Latin1 = Encoding.GetEncoding("ISO-8859-1");

        private readonly ResourceManager _rm = new ResourceManager();
        private readonly Dictionary<string, MessageBasedSession> _sessions =
            new Dictionary<string, MessageBasedSession>(StringComparer.OrdinalIgnoreCase);

        public TransportCapabilities Capabilities { get; } =
            new TransportCapabilities("NI-VISA", discovery: true, serialPoll: true, serviceRequest: true,
                                      deviceClear: true, returnToLocal: true, nativeAddressing: true);

        public IList<string> ListResources(string filter)
        {
            try
            {
                var found = _rm.Find(filter).ToList();
                Log.Debug("VISA Find('" + filter + "') -> " + found.Count + " resource(s)");
                return found;
            }
            catch (Exception ex)
            {
                // VISA raises VI_ERROR_RSRC_NFOUND when nothing matches; that is an expected
                // "no instruments" outcome, not a fault.
                Log.Debug("VISA Find('" + filter + "') found no resources: " + ex.Message);
                return new List<string>();
            }
        }

        public void Open(string resource, int timeoutMs)
        {
            MessageBasedSession session;
            if (!_sessions.TryGetValue(resource, out session))
            {
                Log.Debug("Opening VISA session: " + resource);
                session = (MessageBasedSession)_rm.Open(resource);
                _sessions[resource] = session;
                Log.Info("Opened instrument session: " + resource);
            }
            session.TimeoutMilliseconds = timeoutMs;
        }

        private MessageBasedSession Session(string resource, int timeoutMs)
        {
            Open(resource, timeoutMs);
            return _sessions[resource];
        }

        public void Write(string resource, byte[] payload, int timeoutMs) =>
            Write(resource, payload, timeoutMs, sendEnd: true);

        public void Write(string resource, byte[] payload, int timeoutMs, bool sendEnd)
        {
            // A whole write may be sent again on a new connection; a chunk of a stream may not, since the
            // instrument would get the rest of the stream without its start.
            OnLiveSession(resource, timeoutMs, retry: sendEnd, call: session =>
            {
                // EOI on the last byte: on for a normal/whole write, OFF for an intermediate stream chunk so a
                // mid-message EOI doesn't make a plotter mis-parse a coordinate split across a chunk boundary (#77).
                session.SendEndEnabled = sendEnd;
                try { session.RawIO.Write(payload); }
                finally { if (!sendEnd) session.SendEndEnabled = true; }   // leave the session in the default state
                return true;
            });
        }

        /// <summary>VI_ERROR_CONN_LOST: the session's network connection is gone.</summary>
        private const int ConnectionLostCode = unchecked((int)0xBFFF00A6);

        /// <summary>
        /// Runs <paramref name="call"/> on the resource's session. A LAN instrument that was power-cycled leaves the
        /// session cached here connected to nothing, and every call on it fails with VI_ERROR_CONN_LOST until it is
        /// closed (#181). So that session is dropped, and the call made again on a new one when
        /// <paramref name="retry"/> allows: nothing reached the instrument over the lost connection, so it still
        /// sees the command once. Otherwise the error stands, and the next call opens a new session.
        /// </summary>
        private T OnLiveSession<T>(string resource, int timeoutMs, bool retry, Func<MessageBasedSession, T> call)
        {
            var session = Session(resource, timeoutMs);
            try { return call(session); }
            catch (NativeVisaException ex) when (ex.ErrorCode == ConnectionLostCode && session is TcpipSession)
            {
                Log.Warn("Connection to " + resource + " was lost (the instrument may have restarted); its session was closed" +
                         (retry ? " and the call is being made on a new one." : "."));
                Close(resource);
                if (!retry)
                {
                    SessionChanged?.Invoke(resource, "connection lost: session closed; the next call opens a new one");
                    throw;
                }
                var fresh = Session(resource, timeoutMs);
                SessionChanged?.Invoke(resource, "connection lost: new session, call made again");
                return call(fresh);
            }
        }

        public TransportReadResult Read(string resource, TransportReadRequest request) =>
            // Not made again: the reply it was waiting for belonged to the lost connection.
            OnLiveSession(resource, request.TimeoutMs, retry: false, call: session => Read(session, request));

        private static TransportReadResult Read(MessageBasedSession session, TransportReadRequest request)
        {
            if (request.TermChar.HasValue)
            {
                session.TerminationCharacter = (byte)request.TermChar.Value;
                session.TerminationCharacterEnabled = true;
            }
            else
            {
                session.TerminationCharacterEnabled = false;
            }

            if (request.MaxBytes > 0)
            {
                try
                {
                    byte[] data = session.RawIO.Read(request.MaxBytes, out ReadStatus status);
                    return new TransportReadResult(data, false, status != ReadStatus.MaximumCountReached);
                }
                catch (IOTimeoutException ex)
                {
                    // Bounded read that didn't fill before the timeout: keep the partial data
                    // NI exposes on the exception (free-running instruments / capture chunks).
                    return new TransportReadResult(ex.ActualData ?? Array.Empty<byte>(), true);
                }
            }

            // Unbounded text read: to END/EOI or the termination character, however many reads that takes.
            // One ReadString() stopped after a buffer (~1 KB) and left the rest on the instrument (#141); it
            // also decoded the text itself and threw on bytes >= 0x80. Raw bytes here; Core decodes Latin-1.
            // (Binary block reads use the bounded raw path above with a large MaxBytes.) The first read is small: a
            // large one that the instrument can't answer wedged a Rigol DS1000Z's LAN link (#186).
            return new TransportReadResult(ReplyReader.ReadToEnd((int count, out bool more) =>
            {
                byte[] data = session.RawIO.Read(count, out ReadStatus status);
                more = status == ReadStatus.MaximumCountReached;
                return data;
            }, firstChunkBytes: ReplyReader.FirstChunkBytes), false);
        }

        public int SerialPoll(string resource)
        {
            int stb = OnLiveSession(resource, InstrumentManager.DefaultTimeoutMs, retry: true,
                                    call: session => (int)session.ReadStatusByte());
            Log.Debug("VISA " + resource + " serial poll -> 0x" + stb.ToString("X2"));
            return stb;
        }

        public bool WaitForSrq(string resource, int timeoutMs, out long elapsedMs)
        {
            var session = Session(resource, timeoutMs);
            var watch = Stopwatch.StartNew();
            session.EnableEvent(EventType.ServiceRequest);
            try
            {
                session.WaitOnEvent(EventType.ServiceRequest, timeoutMs);
                watch.Stop();
                elapsedMs = watch.ElapsedMilliseconds;
                Log.Debug("VISA " + resource + " SRQ asserted after " + elapsedMs + "ms");
                return true;
            }
            catch (IOTimeoutException)
            {
                watch.Stop();
                elapsedMs = watch.ElapsedMilliseconds;
                Log.Debug("VISA " + resource + " SRQ wait timed out after " + elapsedMs + "ms");
                return false;
            }
            finally
            {
                try { session.DisableEvent(EventType.ServiceRequest); }
                catch (Exception ex) { Log.Warn("WaitForSrq: DisableEvent failed: " + ex.Message); }
            }
        }

        public void Clear(string resource, int timeoutMs)
        {
            Log.Debug("VISA " + resource + " device clear");
            OnLiveSession(resource, timeoutMs, retry: true, call: session => { session.Clear(); return true; });
        }

        public string ReturnToLocal(string resource, int timeoutMs)
        {
            // Opens the session if needed: after visa_close, or on a fresh server, there is none cached.
            var session = Session(resource, timeoutMs);
            string sent;
            switch (session)
            {
                case GpibSession gpib:
                    // GTL to this device only; REN stays asserted, so other instruments on the bus are untouched.
                    gpib.SendRemoteLocalCommand(GpibInstrumentRemoteLocalMode.GoToLocal);
                    sent = "GPIB Go To Local (GTL)";
                    break;
                case TcpipSession tcpip:
                    tcpip.SendRemoteLocalCommand(RemoteLocalMode.Local);   // VXI-11 device_local / HiSLIP
                    sent = "LAN go-to-local (VXI-11 / HiSLIP)";
                    break;
                case UsbSession usb:
                    usb.SendRemoteLocalCommand(RemoteLocalMode.Local);     // USBTMC USB488 go-to-local
                    sent = "USB-TMC go-to-local";
                    break;
                default:
                    throw new NotSupportedException(resource + " is a " + session.GetType().Name + ", which has no " +
                        "remote/local control, so it cannot be returned to local over this interface.");
            }
            Log.Debug("VISA " + resource + " -> " + sent);
            return sent;
        }

        public GpibStatus DescribeError(Exception ex) => VisaErrorInfo.Describe(ex);

        public IList<string> ListOpen() => _sessions.Keys.ToList();

        public bool Close(string resource)
        {
            MessageBasedSession session;
            if (!_sessions.TryGetValue(resource, out session)) return false;
            _sessions.Remove(resource);
            DisposeSession(resource, session);
            Log.Info("Closed instrument session: " + resource);
            return true;
        }

        // ---- Native NI-488.2 addressing (board / primary / secondary) -----------
        public string NativeQuery(int board, byte primaryAddress, byte secondaryAddress, string command)
        {
            string payload = CommandText.EnsureTerminated(command);
            using (var device = new Device(board, primaryAddress, secondaryAddress))
            {
                device.Write(payload);
                return device.ReadString();
            }
        }

        public void Dispose()
        {
            foreach (var entry in _sessions) DisposeSession(entry.Key, entry.Value);
            _sessions.Clear();
            try { _rm.Dispose(); }
            catch (Exception ex) { Log.Warn("Error disposing VISA resource manager: " + ex.Message); }
        }

        private static void DisposeSession(string resource, MessageBasedSession session)
        {
            try { session.Dispose(); }
            catch (Exception ex) { Log.Warn("Error disposing session " + resource + ": " + ex.Message); }
        }
    }
}
