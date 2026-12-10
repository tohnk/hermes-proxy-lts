using System;
using System.Collections.Generic;
using System.Text;
using System.Net;
using System.Net.Sockets;
using HermesProxy.Enums;
using System.Numerics;
using System.Security.Cryptography;
using System.Threading;
using Framework.Constants;
using Framework.Cryptography;
using Framework;
using Framework.IO;
using Framework.Logging;
using HermesProxy.World.Enums;
using System.Reflection;
using System.Threading.Tasks;
using Framework.Networking;
using HermesProxy.World.Server;
using HashAlgorithm = Framework.Cryptography.HashAlgorithm;

namespace HermesProxy.World.Client
{
    public partial class WorldClient
    {
        private static readonly TimeSpan WorldAuthTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan InstanceSocketWaitTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan RealmSocketWaitTimeout = TimeSpan.FromSeconds(5);
        private static readonly Dictionary<Opcode, Action<WorldClient, WorldPacket>> _staticPacketHandlers = BuildStaticPacketHandlers();

        private readonly TaskCompletionSource<bool> _authentication = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Socket _clientSocket;
        uint _queuePosition;
        string _username;
        Realm _realm;
        LegacyWorldCrypt _worldCrypt;
        GlobalSessionData _globalSession;
        readonly object _sendLock = new();
        readonly object _delayedLock = new();

        // packet order is not always the same as new client, sometimes we need to delay packet until another one
        Dictionary<Opcode, List<WorldPacket>> _delayedPacketsToServer = new();
        Dictionary<Opcode, List<ServerPacket>> _delayedPacketsToClient = new();

        public WorldClient()
        {
        }

        public GlobalSessionData GetSession()
        {
            return _globalSession;
        }

        public GlobalSessionData Session => _globalSession;

        public bool ConnectToWorldServer(Realm realm, GlobalSessionData globalSession)
        {
            if (realm == null || globalSession == null)
                return false;

            Volatile.Write(ref _worldCrypt, null);
            _realm = realm;
            _globalSession = globalSession;
            _username = globalSession.Username;
            lock (_delayedLock)
            {
                _delayedPacketsToServer = new Dictionary<Opcode, List<WorldPacket>>();
                _delayedPacketsToClient = new Dictionary<Opcode, List<ServerPacket>>();
            }

            Log.Print(LogType.Network, "Connecting to world server...");
            try
            {
                var ip = NetworkUtils.ResolveOrDirectIPv4(realm.ExternalAddress);
                Log.Print(LogType.Network, $"World Server address {realm.ExternalAddress}:{realm.Port} resolved as {ip}:{realm.Port}");
                _clientSocket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                var endPoint = new IPEndPoint(ip, realm.Port);
                _clientSocket.BeginConnect(endPoint, ConnectCallback, null);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Socket Error: {ex.Message}");
                _authentication.TrySetResult(false);
            }

            // The receive loop completes this on a different thread.
            if (!_authentication.Task.Wait(WorldAuthTimeout) && _authentication.TrySetResult(false))
                Log.Print(LogType.Error, "Timed out waiting for world server authentication.");

            bool authenticated = _authentication.Task.Result;
            if (!authenticated)
                Disconnect();

            return authenticated;
        }

        public bool IsAuthenticated()
        {
            return _authentication.Task.IsCompletedSuccessfully && _authentication.Task.Result;
        }

        private void OnWorldConnectionClosed()
        {
            var session = GetSession();
            if (!_authentication.TrySetResult(false) && IsAuthenticated() && session != null && session.WorldClient == this)
                session.OnDisconnect();
        }

        private void InitializeEncryption(byte[] sessionKey)
        {
            LegacyWorldCrypt crypt = null;
            switch (Settings.ServerBuild)
            {
                case ClientVersionBuild.V1_12_1_5875:
                case ClientVersionBuild.V1_12_2_6005:
                case ClientVersionBuild.V1_12_3_6141:
                    crypt = new VanillaWorldCrypt();
                    break;
                case ClientVersionBuild.V2_4_3_8606:
                    crypt = new TbcWorldCrypt();
                    break;
            }

            if (crypt != null)
            {
                crypt.Initialize(sessionKey);
                // Publish only after Initialize() finishes so ReceiveLoop never observes an uninitialized cipher.
                Volatile.Write(ref _worldCrypt, crypt);
            }
        }

        public void Disconnect()
        {
            var sock = Interlocked.Exchange(ref _clientSocket, null);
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

            _authentication.TrySetResult(false);

            var session = GetSession();
            if (session != null && session.WorldClient == this)
                session.WorldClient = null;
        }

        public bool IsConnected()
        {
            var sock = Volatile.Read(ref _clientSocket);
            return sock != null && sock.Connected;
        }

        public uint GetQueuePosition()
        {
            return _queuePosition;
        }

        private void ConnectCallback(IAsyncResult AR)
        {
            try
            {
                var sock = Volatile.Read(ref _clientSocket);
                if (sock == null)
                {
                    _authentication.TrySetResult(false);
                    return;
                }
                sock.EndConnect(AR);
                Log.Print(LogType.Network, "Connection established!");
                sock.ReceiveBufferSize = 65535;

                Task.Run(ReceiveLoop);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Connect Error: {ex.Message}");
                _authentication.TrySetResult(false);
            }
        }

        private async Task<bool> ReceiveBufferFully(ArraySegment<byte> bufferToFill)
        {
            int alreadyReceived = 0;
            while (alreadyReceived < bufferToFill.Count)
            {
                var sock = Volatile.Read(ref _clientSocket);
                if (sock == null)
                    return false;

                var tmpArrayBuffer = new ArraySegment<byte>(bufferToFill.Array!, alreadyReceived + bufferToFill.Offset, bufferToFill.Count - alreadyReceived);
                int receive = await sock.ReceiveAsync(tmpArrayBuffer, SocketFlags.None);
                if (receive == 0)
                    return false;
                alreadyReceived += receive;
            }

            return true;
        }

        private async Task ReceiveLoop()
        {
            try
            {
                while (true)
                {
                    byte[] headerBuffer = new byte[LegacyServerPacketHeader.StructSize];
                    if (!await ReceiveBufferFully(headerBuffer))
                    {
                        Log.PrintNet(LogType.Error, LogNetDir.S2P, "Socket Closed By GameWorldServer (header)");
                        OnWorldConnectionClosed();
                        return;
                    }

                    var crypt = Volatile.Read(ref _worldCrypt);
                    if (crypt != null)
                        crypt.Decrypt(headerBuffer, LegacyServerPacketHeader.StructSize);

                    LegacyServerPacketHeader header = new LegacyServerPacketHeader();
                    header.Read(headerBuffer);
                    ushort packetSize = header.Size;

                    if (packetSize != 0)
                    {
                        if (packetSize < 2)
                        {
                            Log.PrintNet(LogType.Error, LogNetDir.S2P, $"Invalid legacy packet size {packetSize} (< 2), closing connection.");
                            OnWorldConnectionClosed();
                            return;
                        }

                        byte[] buffer = new byte[packetSize];

                        // copy the opcode into the new buffer
                        buffer[0] = headerBuffer[2];
                        buffer[1] = headerBuffer[3];

                        if (buffer.Length > 2 && !await ReceiveBufferFully(new ArraySegment<byte>(buffer, 2, buffer.Length - 2)))
                        {
                            Log.PrintNet(LogType.Error, LogNetDir.S2P, "Socket Closed By GameWorldServer (payload)");
                            OnWorldConnectionClosed();
                            return;
                        }

                        using WorldPacket packet = new WorldPacket(buffer);
                        packet.SetReceiveTime(Environment.TickCount);
                        HandlePacket(packet);
                    }
                }
            }
            catch (Exception e)
            {
                Log.PrintNet(LogType.Error, LogNetDir.S2P, $"Packet Read Error: {e.Message}{Environment.NewLine}{e.StackTrace}");
                OnWorldConnectionClosed();
            }
        }

        // C P>S: Sends data to world server
        private void SendPacket(WorldPacket packet)
        {
            if (packet == null)
                return;

            lock (_sendLock)
            {
                var sock = Volatile.Read(ref _clientSocket);
                if (sock == null || !sock.Connected)
                    return;

                try
                {
                    uint payloadSize = packet.GetSize();
                    if (payloadSize > ushort.MaxValue - sizeof(uint))
                    {
                        Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Dropping oversized legacy packet {packet.GetUniversalOpcode(false)} ({payloadSize} bytes exceeds 16-bit header limit).");
                        return;
                    }

                    using ByteBuffer buffer = new ByteBuffer();
                    LegacyClientPacketHeader header = new LegacyClientPacketHeader();

                    header.Size = (ushort)(payloadSize + sizeof(uint)); // size includes the opcode
                    header.Opcode = packet.GetOpcode();
                    header.Write(buffer);

                    Log.PrintNet(LogType.Debug, LogNetDir.P2S, $"Sending opcode {LegacyVersion.GetUniversalOpcode(header.Opcode)} ({header.Opcode}) with size {header.Size}.");

                    byte[] headerArray = buffer.GetData();
                    var crypt = Volatile.Read(ref _worldCrypt);
                    if (crypt != null)
                        crypt.Encrypt(headerArray, LegacyClientPacketHeader.StructSize);
                    buffer.Clear();
                    buffer.WriteBytes(headerArray);

                    buffer.WriteBytes(packet.GetData(), payloadSize);

                    byte[] wireBytes = buffer.GetData();
                    int totalSent = 0;
                    while (totalSent < wireBytes.Length)
                    {
                        int sent = sock.Send(wireBytes, totalSent, wireBytes.Length - totalSent, SocketFlags.None);
                        if (sent <= 0)
                            throw new SocketException((int)SocketError.ConnectionReset);
                        totalSent += sent;
                    }
                }
                catch (Exception ex)
                {
                    Log.PrintNet(LogType.Error, LogNetDir.P2S, $"Packet Write Error: {ex.Message}");
                    _authentication.TrySetResult(false);
                }
            }
        }

        public void SendPacketToClient(ServerPacket packet, Opcode delayUntilOpcode = Opcode.MSG_NULL_ACTION)
        {
            Opcode opcode = packet.GetUniversalOpcode();
            if (delayUntilOpcode != Opcode.MSG_NULL_ACTION)
            {
                lock (_delayedLock)
                {
                    if (!_delayedPacketsToClient.TryGetValue(delayUntilOpcode, out var list))
                    {
                        list = new List<ServerPacket>();
                        _delayedPacketsToClient[delayUntilOpcode] = list;
                    }
                    list.Add(packet);
                }
                return;
            }

            SendPacketToClientDirect(packet);
            SendDelayedPacketsToClientOnOpcode(opcode);
        }

        private void SendPacketToClientDirect(ServerPacket packet)
        {
            var session = GetSession();
            if (session == null)
                return;

            var pendingPackets = session.GameState.PendingUninstancedPackets;
            if (packet.GetConnection() == ConnectionType.Realm)
            {
                var realmSocket = session.RealmSocket;
                if (realmSocket == null)
                {
                    long deadline = Environment.TickCount64 + (long)RealmSocketWaitTimeout.TotalMilliseconds;
                    while ((realmSocket = session.RealmSocket) == null && IsConnected() && Environment.TickCount64 < deadline)
                        Thread.Sleep(25);
                }

                if (realmSocket == null)
                {
                    Log.PrintNet(LogType.Warn, LogNetDir.P2C, $"Dropping realm packet {packet.GetUniversalOpcode()} because RealmSocket is not bound.");
                    return;
                }

                realmSocket.SendPacket(packet);
            }
            else
            {
                if (session.InstanceSocket == null &&
                   !session.GameState.IsConnectedToInstance)
                {
                    lock (pendingPackets)
                    {
                        if (session.InstanceSocket == null &&
                            !session.GameState.IsConnectedToInstance)
                        {
                            pendingPackets.Enqueue(packet);
                            Log.PrintNet(LogType.Warn, LogNetDir.P2C, $"Can't send opcode {packet.GetUniversalOpcode()} ({packet.GetOpcode()}) before entering world! Queue");
                            return;
                        }
                    }
                }

                // Wait boundedly for instance socket to finish connecting; abort cleanly if disconnected or timed out.
                long deadline = Environment.TickCount64 + (long)InstanceSocketWaitTimeout.TotalMilliseconds;
                WorldSocket socket;
                while ((socket = session.InstanceSocket) == null)
                {
                    if (!IsConnected() || !session.GameState.IsConnectedToInstance || Environment.TickCount64 >= deadline)
                    {
                        Log.PrintNet(LogType.Warn, LogNetDir.P2C, $"Timed out or disconnected waiting for InstanceSocket to send {packet.GetUniversalOpcode()}.");
                        return;
                    }

                    Log.PrintNet(LogType.Network, LogNetDir.P2C, $"Waiting to send {packet.GetUniversalOpcode()} ({packet.GetOpcode()}).");
                    Thread.Sleep(100);
                }

                if (pendingPackets.Count > 0)
                {
                    lock (pendingPackets)
                    {
                        while (pendingPackets.TryDequeue(out var oldPacket))
                        {
                            socket.SendPacket(oldPacket);
                        }
                    }
                }

                socket.SendPacket(packet);
            }
        }

        public void SendPacketToServer(WorldPacket packet, Opcode delayUntilOpcode = Opcode.MSG_NULL_ACTION)
        {
            Opcode opcode = packet.GetUniversalOpcode(false);
            if (delayUntilOpcode != Opcode.MSG_NULL_ACTION)
            {
                lock (_delayedLock)
                {
                    if (!_delayedPacketsToServer.TryGetValue(delayUntilOpcode, out var list))
                    {
                        list = new List<WorldPacket>();
                        _delayedPacketsToServer[delayUntilOpcode] = list;
                    }
                    list.Add(packet);
                }
                return;
            }

            SendPacket(packet);
            SendDelayedPacketsToServerOnOpcode(opcode);
        }

        private void SendDelayedPacketsToServerOnOpcode(Opcode opcode)
        {
            List<WorldPacket> toSend = null;
            lock (_delayedLock)
            {
                if (_delayedPacketsToServer.TryGetValue(opcode, out var packets) && packets.Count > 0)
                {
                    toSend = new List<WorldPacket>(packets);
                    packets.Clear();
                }
            }

            if (toSend != null)
            {
                foreach (var pkt in toSend)
                    SendPacket(pkt);
            }
        }

        private void SendDelayedPacketsToClientOnOpcode(Opcode opcode)
        {
            List<ServerPacket> toSend = null;
            lock (_delayedLock)
            {
                if (_delayedPacketsToClient.TryGetValue(opcode, out var packets) && packets.Count > 0)
                {
                    toSend = new List<ServerPacket>(packets);
                    packets.Clear();
                }
            }

            if (toSend != null)
            {
                foreach (var pkt in toSend)
                    SendPacketToClientDirect(pkt);
            }
        }

        private void HandlePacket(WorldPacket packet)
        {
            Opcode universalOpcode = packet.GetUniversalOpcode(false);
            Log.PrintNet(LogType.Debug, LogNetDir.S2P, $"Received opcode {universalOpcode} ({packet.GetOpcode()}).");

            switch (universalOpcode)
            {
                case Opcode.SMSG_AUTH_CHALLENGE:
                    HandleAuthChallenge(packet);
                    break;
                case Opcode.SMSG_AUTH_RESPONSE:
                    HandleAuthResponse(packet);
                    break;
                case Opcode.SMSG_ADDON_INFO:
                    break; // don't need to handle
                default:
                    if (_staticPacketHandlers.TryGetValue(universalOpcode, out var handler))
                    {
                        handler(this, packet);
                    }
                    else
                    {
                        Log.PrintNet(LogType.Warn, LogNetDir.S2P, $"No handler for opcode {universalOpcode} ({packet.GetOpcode()}) (Got unknown packet from WorldServer)");
                        _authentication.TrySetResult(false);
                    }
                    break;
            }

            SendDelayedPacketsToServerOnOpcode(universalOpcode);
        }

        private void HandleAuthChallenge(WorldPacket packet)
        {
            if (Volatile.Read(ref _worldCrypt) != null)
            {
                Log.PrintNet(LogType.Warn, LogNetDir.S2P, "Ignoring duplicate SMSG_AUTH_CHALLENGE after encryption initialized.");
                return;
            }

            if (Settings.ServerBuild >= ClientVersionBuild.V3_3_5a_12340)
            {
                uint one = packet.ReadUInt32();
            }

            uint seed = packet.ReadUInt32();

            if (Settings.ServerBuild >= ClientVersionBuild.V3_3_5a_12340)
            {
                BigInteger seed1 = packet.ReadBytes(16).ToBigInteger();
                BigInteger seed2 = packet.ReadBytes(16).ToBigInteger();
            }

            byte[] bytes = new byte[4];
            RandomNumberGenerator.Fill(bytes);
            uint ourSeed = BitConverter.ToUInt32(bytes, 0);

            SendAuthResponse(ourSeed, seed);
        }

        public void SendAuthResponse(uint clientSeed, uint serverSeed)
        {
            uint zero = 0;

            byte[] authResponse = HashAlgorithm.SHA1.Hash
            (
                Encoding.ASCII.GetBytes(_username.ToUpperInvariant()),
                BitConverter.GetBytes(zero),
                BitConverter.GetBytes(clientSeed),
                BitConverter.GetBytes(serverSeed),
                GetSession().AuthClient.GetSessionKey()
            );

            using WorldPacket packet = new WorldPacket(Opcode.CMSG_AUTH_SESSION);
            packet.WriteUInt32((uint)Settings.ServerBuild);
            packet.WriteUInt32(_realm.Id.Index);
            packet.WriteBytes(_username.ToUpperInvariant().ToCString());

            if (Settings.ServerBuild >= ClientVersionBuild.V3_0_2_9056)
                packet.WriteUInt32(zero); // LoginServerType

            packet.WriteUInt32(clientSeed);

            if (Settings.ServerBuild >= ClientVersionBuild.V3_3_5a_12340)
            {
                packet.WriteUInt32(_realm.Id.Region);
                packet.WriteUInt32(_realm.Id.Site);
                packet.WriteUInt32(_realm.Id.Index);
            }

            if (Settings.ServerBuild >= ClientVersionBuild.V3_2_0_10192)
                packet.WriteUInt64(zero); // DosResponse

            packet.WriteBytes(authResponse);

            // packet.WriteUInt32(zero); // length of addon data
            byte[] addonBytes = new byte[] { 208, 1, 0, 0, 120, 156, 117, 207, 61, 14, 194, 48, 12, 5, 224, 114, 14, 184, 12, 97, 64, 149, 154, 133, 150, 25, 153, 196, 173, 172, 38, 78, 21, 82, 126, 58, 113, 66, 206, 68, 81, 133, 24, 98, 188, 126, 126, 79, 182, 114, 52, 77, 16, 237, 105, 59, 154, 68, 129, 143, 101, 177, 242, 183, 77, 85, 204, 163, 190, 166, 32, 37, 135, 45, 161, 179, 154, 152, 60, 12, 210, 18, 177, 37, 238, 230, 130, 87, 102, 187, 224, 207, 144, 170, 208, 9, 185, 197, 26, 188, 39, 9, 35, 180, 73, 188, 105, 175, 235, 49, 94, 241, 33, 227, 72, 206, 42, 224, 94, 212, 146, 47, 3, 154, 79, 237, 58, 183, 132, 190, 14, 166, 199, 180, 252, 146, 167, 53, 152, 24, 102, 121, 102, 114, 0, 178, 51, 196, 12, 26, 112, 200, 242, 27, 77, 4, 139, 117, 79, 206, 253, 99, 98, 140, 178, 145, 71, 13, 12, 29, 198, 159, 190, 1, 43, 0, 141, 195 };
            packet.WriteBytes(addonBytes);

            SendPacket(packet);

            InitializeEncryption(GetSession().AuthClient.GetSessionKey());
        }

        private void HandleAuthResponse(WorldPacket packet)
        {
            AuthResult result = (AuthResult)packet.ReadUInt8();

            if (!_authentication.Task.IsCompleted)
            {
                uint billingTimeRemaining = packet.ReadUInt32();
                byte billingFlags = packet.ReadUInt8();
                uint billingTimeRested = packet.ReadUInt32();

                if (Settings.ServerBuild >= ClientVersionBuild.V2_0_1_6180)
                {
                    byte expansion = packet.ReadUInt8();
                }
            }

            if (result == AuthResult.AUTH_OK)
            {
                Log.Print(LogType.Network, "Authentication succeeded!");
                if (_queuePosition != 0 && GetSession()?.RealmSocket != null)
                {
                    _queuePosition = 0;
                    GetSession().RealmSocket.SendAuthWaitQue(_queuePosition);
                }
                _authentication.TrySetResult(true);
            }
            else if (result == AuthResult.AUTH_WAIT_QUEUE)
            {
                _queuePosition = packet.ReadUInt32();
                Log.Print(LogType.Network, $"Position in queue is {_queuePosition}.");
                if (_authentication.Task.IsCompleted && GetSession()?.RealmSocket != null)
                    GetSession().RealmSocket.SendAuthWaitQue(_queuePosition);
                _authentication.TrySetResult(true);
            }
            else
            {
                Log.Print(LogType.Network, "Authentication failed!");
                OnWorldConnectionClosed();
            }
        }

        public void SendPing(uint ping, uint latency)
        {
            if (!IsConnected() || (_authentication.Task.IsCompleted && !IsAuthenticated()))
                return;

            using WorldPacket packet = new WorldPacket(Opcode.CMSG_PING);
            packet.WriteUInt32(ping);
            packet.WriteUInt32(latency);
            SendPacket(packet);
        }

        static Dictionary<Opcode, Action<WorldClient, WorldPacket>> BuildStaticPacketHandlers()
        {
            var handlers = new Dictionary<Opcode, Action<WorldClient, WorldPacket>>();

            foreach (var methodInfo in typeof(WorldClient).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                foreach (var msgAttr in methodInfo.GetCustomAttributes<PacketHandlerAttribute>())
                {
                    if (msgAttr == null)
                        continue;

                    if (msgAttr.Opcode == Opcode.MSG_NULL_ACTION)
                        continue;

                    if (handlers.ContainsKey(msgAttr.Opcode))
                    {
                        Log.Print(LogType.Error, $"Tried to override OpcodeHandler of {handlers[msgAttr.Opcode]} with {methodInfo.Name} (Opcode {msgAttr.Opcode})");
                        continue;
                    }

                    var parameters = methodInfo.GetParameters();
                    if (parameters.Length == 0)
                    {
                        Log.Print(LogType.Error, $"Method: {methodInfo.Name} Has no parameters");
                        continue;
                    }

                    if (parameters[0].ParameterType != typeof(WorldPacket))
                    {
                        Log.Print(LogType.Error, $"Method: {methodInfo.Name} has wrong BaseType");
                        continue;
                    }

                    var del = (Action<WorldClient, WorldPacket>)Delegate.CreateDelegate(typeof(Action<WorldClient, WorldPacket>), methodInfo);
                    handlers[msgAttr.Opcode] = del;
                }
            }

            return handlers;
        }
    }
}
