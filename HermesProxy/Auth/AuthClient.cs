using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using HermesProxy.Enums;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Framework.Constants;
using Framework.Cryptography;
using Framework;
using Framework.IO;
using Framework.Logging;
using Framework.Networking;
using HashAlgorithm = Framework.Cryptography.HashAlgorithm;

namespace HermesProxy.Auth
{
    public partial class AuthClient
    {
        private static readonly TimeSpan AuthTimeout = TimeSpan.FromSeconds(15);
        private static readonly TimeSpan RealmListTimeout = TimeSpan.FromSeconds(10);
        private const int MaxAuthRecvBufferSize = 256 * 1024;

        // For ez debugging: Call this function wherever you want
        private static readonly Action<ByteBuffer> _debugTraceBreakpointHandler = (b) =>
        {
#if DEBUG
            // Debugger.Log(0, "TraceMe", $"{b}");
#endif
        };

        GlobalSessionData _globalSession;
        Socket _clientSocket;
        readonly List<byte> _recvBuffer = new();
        readonly object _recvLock = new();
        TaskCompletionSource<AuthResult> _response;
        TaskCompletionSource _hasRealmlist;
        volatile bool _realmlistRequestIsPending;
        byte[] _passwordHash;
        byte[] _sessionKey = Array.Empty<byte>();
        byte[] _m2;
        string _username;
        string _locale;

        public AuthClient(GlobalSessionData globalSession)
        {
            _globalSession = globalSession;
        }

        public GlobalSessionData GetSession()
        {
            return _globalSession;
        }

        internal static byte[] ToFixedLittleEndian(BigInteger value, int size)
        {
            byte[] raw = value.ToByteArray(isUnsigned: true, isBigEndian: false);
            if (raw.Length == size)
                return raw;

            byte[] padded = new byte[size];
            int copyLen = Math.Min(raw.Length, size);
            Buffer.BlockCopy(raw, 0, padded, 0, copyLen);
            return padded;
        }

        public AuthResult ConnectToAuthServer(string username, string password, string locale)
        {
            if (string.IsNullOrEmpty(username) || username.Length > 255)
                return AuthResult.FAIL_UNKNOWN_ACCOUNT;

            Disconnect();

            _username = username;
            _locale = locale;

            _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _hasRealmlist = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _realmlistRequestIsPending = false;
            lock (_recvLock)
                _recvBuffer.Clear();

            string authstring = $"{_username}:{password}";
            _passwordHash = HashAlgorithm.SHA1.Hash(Encoding.ASCII.GetBytes(authstring.ToUpperInvariant()));

            try
            {
                var serverIpAddress = NetworkUtils.ResolveOrDirectIPv4(Settings.ServerAddress);
                Log.PrintNet(LogType.Network, LogNetDir.P2S, $"Connecting to auth server... (realmlist addr: {Settings.ServerAddress}:{Settings.ServerPort}) (resolved as: {serverIpAddress}:{Settings.ServerPort})");
                _clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                var endPoint = new IPEndPoint(serverIpAddress, Settings.ServerPort);
                _clientSocket.BeginConnect(endPoint, ConnectCallback, null);
            }
            catch (Exception ex)
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Socket Error: {ex.Message}");
                _response.TrySetResult(AuthResult.FAIL_INTERNAL_ERROR);
            }

            if (!_response.Task.Wait(AuthTimeout))
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, "Timed out waiting for auth server response.");
                _response.TrySetResult(AuthResult.FAIL_INTERNAL_ERROR);
                Disconnect();
            }

            return _response.Task.Result;
        }

        public AuthResult Reconnect()
        {
            if (string.IsNullOrEmpty(_username) || _username.Length > 255)
                return AuthResult.FAIL_INTERNAL_ERROR;

            Disconnect();

            _response = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _hasRealmlist = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _realmlistRequestIsPending = false;
            lock (_recvLock)
                _recvBuffer.Clear();

            try
            {
                var serverIpAddress = NetworkUtils.ResolveOrDirectIPv4(Settings.ServerAddress);
                Log.PrintNet(LogType.Network, LogNetDir.P2S, $"Reconnecting to auth server... (realmlist addr: {Settings.ServerAddress}:{Settings.ServerPort}) (resolved as: {serverIpAddress}:{Settings.ServerPort})");
                _clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                var endPoint = new IPEndPoint(serverIpAddress, Settings.ServerPort);
                _clientSocket.BeginConnect(endPoint, ConnectCallback, null);
            }
            catch (Exception ex)
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Socket Error: {ex.Message}");
                _response.TrySetResult(AuthResult.FAIL_INTERNAL_ERROR);
            }

            if (!_response.Task.Wait(AuthTimeout))
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, "Timed out waiting for auth server reconnect.");
                _response.TrySetResult(AuthResult.FAIL_INTERNAL_ERROR);
                Disconnect();
            }

            return _response.Task.Result;
        }

        private void SetAuthResponse(AuthResult response)
        {
            _response?.TrySetResult(response);
        }

        private void FailPendingWaits()
        {
            SetAuthResponse(AuthResult.FAIL_INTERNAL_ERROR);
            _realmlistRequestIsPending = false;
            _hasRealmlist?.TrySetResult();
        }

        public void Disconnect()
        {
            var sock = _clientSocket;
            _clientSocket = null;
            if (sock != null)
            {
                try
                {
                    if (sock.Connected)
                        sock.Shutdown(SocketShutdown.Both);
                }
                catch { }
                try
                {
                    sock.Close();
                }
                catch { }
                try
                {
                    sock.Dispose();
                }
                catch { }
            }

            FailPendingWaits();
        }

        public bool IsConnected()
        {
            var sock = _clientSocket;
            return sock != null && sock.Connected;
        }

        public byte[] GetSessionKey()
        {
            return _sessionKey;
        }

        private void ConnectCallback(IAsyncResult AR)
        {
            try
            {
                var sock = _clientSocket;
                if (sock == null)
                {
                    FailPendingWaits();
                    return;
                }
                sock.EndConnect(AR);
                sock.ReceiveBufferSize = 65535;
                byte[] buffer = new byte[sock.ReceiveBufferSize];
                sock.BeginReceive(buffer, 0, buffer.Length, SocketFlags.None, ReceiveCallback, buffer);
                SendLogonChallenge(false);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Connect Error: {ex.Message}");
                FailPendingWaits();
            }
        }

        private void ReconnectCallback(IAsyncResult AR)
        {
            try
            {
                var sock = _clientSocket;
                if (sock == null)
                {
                    FailPendingWaits();
                    return;
                }
                sock.EndConnect(AR);
                sock.ReceiveBufferSize = 65535;
                byte[] buffer = new byte[sock.ReceiveBufferSize];
                sock.BeginReceive(buffer, 0, buffer.Length, SocketFlags.None, ReceiveCallback, buffer);
                SendLogonChallenge(true);
            }
            catch (Exception ex)
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Connect Error: {ex.Message}");
                FailPendingWaits();
            }
        }

        private void ReceiveCallback(IAsyncResult AR)
        {
            try
            {
                var sock = _clientSocket;
                if (sock == null)
                    return;

                int received = sock.EndReceive(AR);

                if (received == 0)
                {
                    Log.PrintNet(LogType.Error, LogNetDir.S2P, "Socket Closed By Server");
                    FailPendingWaits();
                    return;
                }

                byte[] oldBuffer = (byte[])AR.AsyncState;
                ProcessIncomingBytes(oldBuffer, received);

                if (!IsConnected())
                    return;

                byte[] newBuffer = new byte[sock.ReceiveBufferSize];
                sock.BeginReceive(newBuffer, 0, newBuffer.Length, SocketFlags.None, ReceiveCallback, newBuffer);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Packet Read Error: {ex.Message}");
                FailPendingWaits();
            }
        }

        internal void ProcessIncomingBytes(byte[] data, int received)
        {
            lock (_recvLock)
            {
                if (_recvBuffer.Count + received > MaxAuthRecvBufferSize)
                {
                    Log.PrintNet(LogType.Error, LogNetDir.S2P, "AuthClient receive buffer exceeded limit, disconnecting.");
                    Disconnect();
                    return;
                }

                _recvBuffer.AddRange(new ArraySegment<byte>(data, 0, received));

                while (TryExtractAuthFrame(_recvBuffer, out byte[] frame))
                {
                    HandlePacket(frame, frame.Length);
                }
            }
        }

        internal static bool TryExtractAuthFrame(List<byte> buffer, out byte[] frame)
        {
            frame = null;
            if (buffer.Count == 0)
                return false;

            AuthCommand opcode = (AuthCommand)buffer[0];
            int expectedLength;

            switch (opcode)
            {
                case AuthCommand.LOGON_CHALLENGE:
                {
                    if (buffer.Count < 3)
                        return false;
                    AuthResult err = (AuthResult)buffer[2];
                    if (err != AuthResult.SUCCESS)
                    {
                        expectedLength = 3;
                    }
                    else
                    {
                        // 1(op) + 1(unk) + 1(err) + 32(B) + 1(gLen)
                        int pos = 3 + 32;
                        if (buffer.Count < pos + 1)
                            return false;
                        int gLen = buffer[pos++];
                        pos += gLen;
                        if (buffer.Count < pos + 1)
                            return false;
                        int nLen = buffer[pos++];
                        pos += nLen + 32 + 16; // N + salt + versionChallenge
                        if (buffer.Count < pos + 1)
                            return false;
                        byte secFlags = buffer[pos++];
                        if ((secFlags & 0x01) != 0) pos += 20; // PIN (4 + 16)
                        if ((secFlags & 0x02) != 0) pos += 12; // Matrix
                        if ((secFlags & 0x04) != 0) pos += 1;  // Security token
                        expectedLength = pos;
                    }
                    break;
                }
                case AuthCommand.LOGON_PROOF:
                {
                    if (buffer.Count < 2)
                        return false;
                    AuthResult err = (AuthResult)buffer[1];
                    if (err != AuthResult.SUCCESS)
                    {
                        expectedLength = Settings.ServerBuild < ClientVersionBuild.V2_0_3_6299 ? 2 : Math.Min(buffer.Count, 4);
                        if (Settings.ServerBuild >= ClientVersionBuild.V2_0_3_6299 && buffer.Count < 2)
                            return false;
                    }
                    else
                    {
                        int extra = Settings.ServerBuild < ClientVersionBuild.V2_0_3_6299 ? 4
                            : (Settings.ServerBuild < ClientVersionBuild.V2_4_0_8089 ? 6 : 10);
                        expectedLength = 2 + 20 + extra;
                    }
                    break;
                }
                case AuthCommand.RECONNECT_CHALLENGE:
                {
                    if (buffer.Count < 2)
                        return false;
                    expectedLength = buffer[1] == 0 ? 34 : 2;
                    break;
                }
                case AuthCommand.RECONNECT_PROOF:
                {
                    if (buffer.Count < 2)
                        return false;
                    expectedLength = Settings.ServerBuild < ClientVersionBuild.V2_0_3_6299 ? 2 : (buffer.Count >= 4 ? 4 : 2);
                    break;
                }
                case AuthCommand.REALM_LIST:
                {
                    if (buffer.Count < 3)
                        return false;
                    ushort bodyLen = (ushort)(buffer[1] | (buffer[2] << 8));
                    expectedLength = 3 + bodyLen;
                    break;
                }
                default:
                    // Unknown opcode: consume entire buffer so HandlePacket logs and fails cleanly.
                    expectedLength = buffer.Count;
                    break;
            }

            if (buffer.Count < expectedLength)
                return false;

            frame = new byte[expectedLength];
            buffer.CopyTo(0, frame, 0, expectedLength);
            buffer.RemoveRange(0, expectedLength);
            return true;
        }

        private void SendCallback(IAsyncResult AR)
        {
            try
            {
                _clientSocket?.EndSend(AR);
            }
            catch (Exception ex)
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Packet Send Error: {ex.Message}");
                FailPendingWaits();
            }
        }

        // C P>R: Sends data to realm server
        private void SendPacket(ByteBuffer packet)
        {
            try
            {
                var sock = _clientSocket;
                if (sock == null || !sock.Connected)
                {
                    FailPendingWaits();
                    return;
                }

                byte[] data = packet.GetData();
                sock.BeginSend(data, 0, data.Length, SocketFlags.None, SendCallback, null);
            }
            catch (Exception ex)
            {
                Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Packet Write Error: {ex.Message}");
                FailPendingWaits();
            }
        }

        private void HandlePacket(byte[] buffer, int size)
        {
            using ByteBuffer packet = new ByteBuffer(buffer);
            AuthCommand opcode = (AuthCommand)packet.ReadUInt8();
            Log.PrintNet(LogType.Debug, LogNetDir.S2P, $"Received opcode {opcode} size {size}.");

            switch (opcode)
            {
                case AuthCommand.LOGON_CHALLENGE:
                    HandleLogonChallenge(packet);
                    break;
                case AuthCommand.LOGON_PROOF:
                    HandleLogonProof(packet);
                    break;
                case AuthCommand.RECONNECT_CHALLENGE:
                    HandleReconnectChallenge(packet);
                    break;
                case AuthCommand.RECONNECT_PROOF:
                    HandleReconnectProof(packet);
                    break;
                case AuthCommand.REALM_LIST:
                    HandleRealmList(packet);
                    break;
                default:
                    Log.PrintNet(LogType.Error, LogNetDir.S2P, $"No handler for opcode {opcode}!");
                    FailPendingWaits();
                    break;
            }
        }

        private void SendLogonChallenge(bool reconnect)
        {
            byte[] usernameBytes = Encoding.ASCII.GetBytes(_username);
            if (usernameBytes.Length > byte.MaxValue)
            {
                SetAuthResponse(AuthResult.FAIL_UNKNOWN_ACCOUNT);
                return;
            }

            using ByteBuffer buffer = new ByteBuffer();
            buffer.WriteUInt8((byte)(reconnect ? AuthCommand.RECONNECT_CHALLENGE : AuthCommand.LOGON_CHALLENGE));
            buffer.WriteUInt8((byte)(LegacyVersion.ExpansionVersion > 1 ? 8 : 3));
            buffer.WriteUInt16((ushort)(usernameBytes.Length + 30));
            buffer.WriteBytes(Encoding.ASCII.GetBytes("WoW"));
            buffer.WriteUInt8(0);
            buffer.WriteUInt8(LegacyVersion.ExpansionVersion);
            buffer.WriteUInt8(LegacyVersion.MajorVersion);
            buffer.WriteUInt8(LegacyVersion.MinorVersion);
            buffer.WriteUInt16((ushort)Settings.ServerBuild);
            buffer.WriteBytes(Encoding.ASCII.GetBytes(Settings.ReportedPlatform.Reverse()));
            buffer.WriteUInt8(0);
            buffer.WriteBytes(Encoding.ASCII.GetBytes(Settings.ReportedOS.Reverse()));
            buffer.WriteUInt8(0);
            buffer.WriteBytes(Encoding.ASCII.GetBytes(_locale.Reverse()));
            buffer.WriteUInt32(0x3C); // timezone_bias
            buffer.WriteUInt32(0x01_00_00_7F); // IP (127.0.0.1)
            buffer.WriteUInt8((byte)usernameBytes.Length);
            buffer.WriteBytes(usernameBytes);
            SendPacket(buffer);
        }

        private void HandleLogonChallenge(ByteBuffer packet)
        {
            byte unk2 = packet.ReadUInt8();
            AuthResult error = (AuthResult)packet.ReadUInt8();
            if (error != AuthResult.SUCCESS)
            {
                Log.Print(LogType.Error, $"Login failed. Reason: {error}");
                SetAuthResponse(error);
                return;
            }

            byte[] challenge_B = packet.ReadBytes(32);
            byte challenge_gLen = packet.ReadUInt8();
            byte[] challenge_g = packet.ReadBytes(challenge_gLen);
            byte challenge_nLen = packet.ReadUInt8();
            byte[] challenge_N = packet.ReadBytes(challenge_nLen);
            byte[] challenge_salt = packet.ReadBytes(32);
            byte[] challenge_version = packet.ReadBytes(16);
            byte challenge_securityFlags = packet.ReadUInt8();

            if (challenge_gLen == 0 || challenge_nLen == 0)
            {
                SetAuthResponse(AuthResult.FAIL_INTERNAL_ERROR);
                return;
            }

            BigInteger N, A, B, a, u, x, S, g, k;
            k = new BigInteger(3);

            B = challenge_B.ToBigInteger();
            g = challenge_g.ToBigInteger();
            N = challenge_N.ToBigInteger();

            if (N <= 1 || B % N == 0)
            {
                Log.Print(LogType.Error, "AuthClient: Invalid SRP6 parameters (N <= 1 or B == 0 mod N).");
                SetAuthResponse(AuthResult.FAIL_INTERNAL_ERROR);
                return;
            }

            x = HashAlgorithm.SHA1.Hash(challenge_salt, _passwordHash).ToBigInteger();

            byte[] randBytes = new byte[19];
            do
            {
                RandomNumberGenerator.Fill(randBytes);
                a = randBytes.ToBigInteger();
                A = g.ModPow(a, N);
            } while (A % N == 0);

            byte[] aBytes = ToFixedLittleEndian(A, 32);

            u = HashAlgorithm.SHA1.Hash(aBytes, challenge_B).ToBigInteger();

            // compute session key
            BigInteger baseS = (B + k * (N - g.ModPow(x, N))) % N;
            if (baseS < 0)
                baseS += N;
            S = baseS.ModPow(a + (u * x), N);

            byte[] sData = ToFixedLittleEndian(S, 32);
            byte[] keyData = new byte[40];
            byte[] temp = new byte[16];

            // take every even indices byte, hash, store in even indices
            for (int i = 0; i < 16; ++i)
                temp[i] = sData[i * 2];
            byte[] keyHash = HashAlgorithm.SHA1.Hash(temp);
            for (int i = 0; i < 20; ++i)
                keyData[i * 2] = keyHash[i];

            // do the same for odd indices
            for (int i = 0; i < 16; ++i)
                temp[i] = sData[i * 2 + 1];
            keyHash = HashAlgorithm.SHA1.Hash(temp);
            for (int i = 0; i < 20; ++i)
                keyData[i * 2 + 1] = keyHash[i];

            _sessionKey = keyData;

            // XOR the hashes of N and g together
            byte[] gNHash = new byte[20];
            byte[] nHash = HashAlgorithm.SHA1.Hash(challenge_N);
            for (int i = 0; i < 20; ++i)
                gNHash[i] = nHash[i];

            byte[] gHash = HashAlgorithm.SHA1.Hash(challenge_g);
            for (int i = 0; i < 20; ++i)
                gNHash[i] ^= gHash[i];

            byte[] userHash = HashAlgorithm.SHA1.Hash(Encoding.ASCII.GetBytes(_username.ToUpperInvariant()));

            byte[] m1Hash = HashAlgorithm.SHA1.Hash
            (
                gNHash,
                userHash,
                challenge_salt,
                aBytes,
                challenge_B,
                _sessionKey
            );

            // expected proof for server
            _m2 = HashAlgorithm.SHA1.Hash(aBytes, m1Hash, _sessionKey);

            SendLogonProof(aBytes, m1Hash, new byte[20]);
        }

        private void SendLogonProof(byte[] A, byte[] M1, byte[] crc)
        {
            using ByteBuffer buffer = new ByteBuffer();
            buffer.WriteUInt8((byte)AuthCommand.LOGON_PROOF);
            buffer.WriteBytes(A);
            buffer.WriteBytes(M1);
            buffer.WriteBytes(crc);
            buffer.WriteUInt8(0);
            buffer.WriteUInt8(0);

            _debugTraceBreakpointHandler(buffer);

            SendPacket(buffer);
        }

        private void HandleLogonProof(ByteBuffer packet)
        {
            AuthResult error = (AuthResult)packet.ReadUInt8();
            if (error != AuthResult.SUCCESS)
            {
                Log.Print(LogType.Error, $"Login failed. Reason: {error}");
                SetAuthResponse(error);
                return;
            }

            byte[] M2 = packet.ReadBytes(20);
            uint accountFlags = 0;
            uint surveyId = 0;
            ushort loginFlags = 0;

            if (Settings.ServerBuild < ClientVersionBuild.V2_0_3_6299)
            {
                surveyId = packet.ReadUInt32();
            }
            else if (Settings.ServerBuild < ClientVersionBuild.V2_4_0_8089)
            {
                surveyId = packet.ReadUInt32();
                loginFlags = packet.ReadUInt16();
            }
            else
            {
                accountFlags = packet.ReadUInt32();
                surveyId = packet.ReadUInt32();
                loginFlags = packet.ReadUInt16();
            }

            bool equal = _m2 != null && _m2.Length == 20 && M2.Length == 20 &&
                         CryptographicOperations.FixedTimeEquals(_m2, M2);

            if (!equal)
            {
                Log.Print(LogType.Error, "Authentication failed!");
                SetAuthResponse(AuthResult.FAIL_INTERNAL_ERROR);
            }
            else
            {
                Log.Print(LogType.Network, "Authentication succeeded!");
                SetAuthResponse(AuthResult.SUCCESS);
            }
        }

        public void HandleReconnectChallenge(ByteBuffer packet)
        {
            byte error = packet.ReadUInt8();
            if (error != 0)
            {
                SetAuthResponse((AuthResult)error);
                return;
            }

            byte[] reconnectProof = packet.ReadBytes(16);
            packet.ReadBytes(16); // version challenge

            byte[] R1 = new byte[16];
            RandomNumberGenerator.Fill(R1);
            byte[] R2 = HashAlgorithm.SHA1.Hash(Encoding.ASCII.GetBytes(_username), R1, reconnectProof, GetSessionKey());
            byte[] R3 = HashAlgorithm.SHA1.Hash(R1, new byte[20]); // version challenge not actually used on reconnect

            SendReconnectProof(R1, R2, R3);
        }

        private void SendReconnectProof(byte[] R1, byte[] R2, byte[] R3)
        {
            using ByteBuffer buffer = new ByteBuffer();
            buffer.WriteUInt8((byte)AuthCommand.RECONNECT_PROOF);
            buffer.WriteBytes(R1); // size 16
            buffer.WriteBytes(R2); // size 20
            buffer.WriteBytes(R3); // size 20
            buffer.WriteUInt8(0);
            SendPacket(buffer);
        }

        public void HandleReconnectProof(ByteBuffer packet)
        {
            AuthResult error = (AuthResult)packet.ReadUInt8();
            if (error != AuthResult.SUCCESS)
            {
                Log.Print(LogType.Error, $"Reconnect failed. Reason: {error}");
                SetAuthResponse(error);
                return;
            }

            SetAuthResponse(AuthResult.SUCCESS);
        }

        public void SendRealmListUpdateRequest()
        {
            Log.Print(LogType.Server, $"Requesting RealmList update for {_username}");
            _hasRealmlist = new(TaskCreationOptions.RunContinuationsAsynchronously);
            using ByteBuffer buffer = new ByteBuffer();
            buffer.WriteUInt8((byte)AuthCommand.REALM_LIST);
            for (int i = 0; i < 4; i++)
                buffer.WriteUInt8(0);
            _realmlistRequestIsPending = true;
            SendPacket(buffer);
        }

        private void HandleRealmList(ByteBuffer packet)
        {
            packet.ReadUInt16(); // packet size
            packet.ReadUInt32(); // unused
            ushort realmsCount = 0;

            if (Settings.ServerBuild < ClientVersionBuild.V2_0_3_6299)
            {
                realmsCount = packet.ReadUInt8();
            }
            else
            {
                realmsCount = packet.ReadUInt16();
            }

            Log.Print(LogType.Network, $"Received {realmsCount} realms.");
            List<RealmInfo> realmList = new List<RealmInfo>();

            for (ushort i = 0; i < realmsCount; i++)
            {
                RealmInfo realmInfo = new RealmInfo();
                realmInfo.ID = i;

                if (Settings.ServerBuild < ClientVersionBuild.V2_0_3_6299)
                {
                    realmInfo.Type = (RealmType)packet.ReadUInt32();
                }
                else
                {
                    realmInfo.Type = (RealmType)packet.ReadUInt8();
                    realmInfo.IsLocked = packet.ReadUInt8();
                }

                realmInfo.Flags = (RealmFlags)packet.ReadUInt8();
                realmInfo.Name = packet.ReadCString();
                string addressAndPort = packet.ReadCString();
                int lastColon = addressAndPort.LastIndexOf(':');
                ushort parsedPort = 0;
                bool validEndpoint = lastColon > 0 && lastColon < addressAndPort.Length - 1 &&
                                     ushort.TryParse(addressAndPort.Substring(lastColon + 1).Trim(), out parsedPort);
                if (validEndpoint)
                {
                    realmInfo.Address = addressAndPort.Substring(0, lastColon).Trim().Trim('[', ']');
                    realmInfo.Port = parsedPort;
                }
                else
                {
                    Log.Print(LogType.Warn, $"Skipping realm '{realmInfo.Name}' with invalid address '{addressAndPort}'.");
                    realmInfo.Address = string.Empty;
                    realmInfo.Port = 0;
                }
                realmInfo.Population = packet.ReadFloat();
                realmInfo.CharacterCount = packet.ReadUInt8();
                realmInfo.Timezone = packet.ReadUInt8();
                packet.ReadUInt8(); // unk

                if ((realmInfo.Flags & RealmFlags.SpecifyBuild) != 0)
                {
                    realmInfo.VersionMajor = packet.ReadUInt8();
                    realmInfo.VersionMinor = packet.ReadUInt8();
                    realmInfo.VersonBugfix = packet.ReadUInt8();
                    realmInfo.Build = packet.ReadUInt16();
                }

                if (validEndpoint)
                    realmList.Add(realmInfo);
            }

            GetSession()?.RealmManager?.UpdateRealms(realmList);
            _realmlistRequestIsPending = false;
            _hasRealmlist?.TrySetResult();
        }

        public void WaitOrRequestRealmList()
        {
            if (!IsConnected())
                return;

            var currentTask = _hasRealmlist?.Task;
            if (!_realmlistRequestIsPending || currentTask == null || !currentTask.Wait(TimeSpan.FromSeconds(2)))
                SendRealmListUpdateRequest();

            var waitTask = _hasRealmlist?.Task;
            if (waitTask != null && !waitTask.Wait(RealmListTimeout))
                Log.PrintNet(LogType.Warn, LogNetDir.S2P, "Timed out waiting for RealmList response.");
        }
    }
}
