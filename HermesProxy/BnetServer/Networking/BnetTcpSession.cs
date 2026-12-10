// Copyright (c) CypherCore <http://github.com/CypherCore> All rights reserved.
// Licensed under the GNU GENERAL PUBLIC LICENSE. See LICENSE file in the project root for full license information.

using Bgs.Protocol;
using Framework.Constants;
using Framework.IO;
using Framework.Logging;
using Framework.Networking;
using Google.Protobuf;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading.Tasks;
using BNetServer.Services;
using HermesProxy.World;
using HermesProxy.World.Enums;

namespace BNetServer.Networking
{
    public class BnetTcpSession : SSLSocket, BnetServices.INetwork
    {
        private readonly BnetServices.ServiceManager _handlerManager;

        public BnetTcpSession(Socket socket) : base(socket)
        {
            _handlerManager = new BnetServices.ServiceManager("BnetTcp", this, initialSession: null);
        }

        public override void Accept()
        {
            string ipAddress = GetRemoteIpEndPoint().ToString();
            Log.Print(LogType.Server, $"Accepting connection from {ipAddress}.");
            AsyncHandshake(BnetServerCertificate.Certificate);
        }

        public override bool Update()
        {
            if (!base.Update())
                return false;

            return true;
        }

        private const int MaxHeaderLength = 4096;
        private const uint MaxPayloadLength = 64 * 1024;
        private const int MaxBufferSize = 128 * 1024;

        private List<byte> _currentBuffer = new List<byte>();

        public override async Task ReadHandler(byte[] data, int receivedLength)
        {
            if (!IsOpen())
                return;

            if (receivedLength <= 0 || receivedLength > data.Length)
            {
                CloseSocket();
                return;
            }

            if (_currentBuffer.Count + receivedLength > MaxBufferSize)
            {
                Log.Print(LogType.Error, $"BnetTcpSession: receive buffer exceeded limit ({MaxBufferSize}) from {GetRemoteIpEndPoint()}, closing.");
                CloseSocket();
                return;
            }

            _currentBuffer.AddRange(new ArraySegment<byte>(data, 0, receivedLength));

            await ProcessCurrentBuffer();

            if (IsOpen())
                await AsyncRead();
        }

        private Task ProcessCurrentBuffer()
        {
            while (_currentBuffer.Count >= 2)
            {
                int headerLength = (_currentBuffer[0] << 8) | _currentBuffer[1];
                if (headerLength <= 0 || headerLength > MaxHeaderLength)
                {
                    Log.Print(LogType.Error, $"BnetTcpSession: invalid header length {headerLength} from {GetRemoteIpEndPoint()}, closing.");
                    CloseSocket();
                    return Task.CompletedTask;
                }

                if (_currentBuffer.Count < 2 + headerLength)
                    return Task.CompletedTask; // we don't have enough buffer yet

                var headerBuffer = new byte[headerLength];
                _currentBuffer.CopyTo(2, headerBuffer, 0, headerLength);

                Header header;
                try
                {
                    header = new Header();
                    header.MergeFrom(headerBuffer);
                }
                catch (Exception ex)
                {
                    Log.Print(LogType.Error, $"BnetTcpSession: malformed RPC header from {GetRemoteIpEndPoint()}: {ex.Message}");
                    CloseSocket();
                    return Task.CompletedTask;
                }

                if (header.Size > MaxPayloadLength)
                {
                    Log.Print(LogType.Error, $"BnetTcpSession: payload size {header.Size} exceeds limit ({MaxPayloadLength}) from {GetRemoteIpEndPoint()}, closing.");
                    CloseSocket();
                    return Task.CompletedTask;
                }

                int payloadLength = (int)header.Size;
                int totalLength = 2 + headerLength + payloadLength;

                if (_currentBuffer.Count < totalLength)
                    return Task.CompletedTask; // we don't have enough buffer yet

                var payloadBuffer = new byte[payloadLength];
                if (payloadLength > 0)
                    _currentBuffer.CopyTo(2 + headerLength, payloadBuffer, 0, payloadLength);
                _currentBuffer.RemoveRange(0, totalLength);

                var stream = new CodedInputStream(payloadBuffer);
                if (header.ServiceId != 0xFE && header.ServiceHash != 0)
                {
                    _handlerManager.Invoke(header.ServiceId, (OriginalHash)header.ServiceHash, header.MethodId, header.Token, stream);
                }
            }

            return Task.CompletedTask;
        }

        public void SendRpcMessage(uint serviceId, OriginalHash service, uint methodId, uint token, BattlenetRpcErrorCode status, IMessage? message)
        {
            Header header = new();
            header.Token = token;
            header.Status = (uint)status;
            header.ServiceId = serviceId;
            header.ServiceHash = (uint)service;
            header.MethodId = methodId;
            if (message != null)
                header.Size = (uint)message.CalculateSize();

            ByteBuffer buffer = new();
            buffer.WriteBytes(GetHeaderSize(header), 2);
            buffer.WriteBytes(header.ToByteArray());
            if (message != null)
                buffer.WriteBytes(message.ToByteArray());

            _ = AsyncWrite(buffer.GetData());
        }

        public byte[] GetHeaderSize(Header header)
        {
            var size = (ushort)header.CalculateSize();
            byte[] bytes = new byte[2];
            bytes[0] = (byte)((size >> 8) & 0xff);
            bytes[1] = (byte)(size & 0xff);
            return bytes;
        }
    }

    public class AccountInfo
    {   
        public uint Id;
        public WowGuid128 BnetAccountGuid => WowGuid128.Create(HighGuidType703.BNetAccount, Id);
        public string Login;
        public uint LoginTicketExpiry;
        public bool IsBanned;
        public bool IsPermanenetlyBanned;

        public Dictionary<uint, GameAccountInfo> GameAccounts;

        public AccountInfo(string name)
        {
            Id = 1;
            Login = name;
            LoginTicketExpiry = (uint)(Time.UnixTime + 10000);
            IsBanned = false;
            IsPermanenetlyBanned = false;

            GameAccounts = new Dictionary<uint, GameAccountInfo>();
            var account = new GameAccountInfo(name);
            GameAccounts[1] = account;
        }
    }

    public class GameAccountInfo
    {
        public uint Id;
        public WowGuid128 WoWAccountGuid => WowGuid128.Create(HighGuidType703.WowAccount, Id);
        public string Name;
        public string DisplayName;
        public uint UnbanDate;
        public bool IsBanned;
        public bool IsPermanenetlyBanned;

        public GameAccountInfo(string name)
        {
            Id = 1;
            Name = name;
            UnbanDate = 0;
            IsPermanenetlyBanned = false;
            IsBanned = IsPermanenetlyBanned || UnbanDate > Time.UnixTime;

            int hashPos = Name.IndexOf('#');
            if (hashPos != -1)
                DisplayName = "WoW" + Name[(hashPos + 1)..];
            else
                DisplayName = Name;
        }
    }
}
