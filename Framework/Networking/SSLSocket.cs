/*
 * Copyright (C) 2012-2020 CypherCore <http://github.com/CypherCore>
 * 
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */

using Framework.Logging;
using System;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;

namespace Framework.Networking
{
    public abstract class SSLSocket : ISocket, IDisposable
    {
        Socket _socket;
        internal SslStream _stream;
        IPEndPoint _remoteEndPoint;
        byte[] _receiveBuffer;
        readonly SemaphoreSlim _writeLock = new(1, 1);
        int _closed;
        int _disposed;

        protected SSLSocket(Socket socket)
        {
            _socket = socket;
            _remoteEndPoint = (IPEndPoint)_socket.RemoteEndPoint;
            _receiveBuffer = new byte[ushort.MaxValue];

            _stream = new SslStream(new NetworkStream(socket, ownsSocket: false), false);
        }

        public virtual void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            _receiveBuffer = null;
            try { _stream?.Dispose(); } catch { }
            try { _socket?.Dispose(); } catch { }
        }

        public abstract void Accept();

        public virtual bool Update()
        {
            return IsOpen();
        }

        public IPEndPoint GetRemoteIpEndPoint()
        {
            return _remoteEndPoint;
        }

        public async Task AsyncRead()
        {
            if (!IsOpen())
                return;

            try
            {
                var buffer = _receiveBuffer;
                if (buffer == null)
                    return;

                var result = await _stream.ReadAsync(buffer, 0, buffer.Length);
                if (result == 0)
                {
                    CloseSocket();
                    return;
                }

                await ReadHandler(buffer, result);
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref _closed) == 0)
                    Log.outException(ex);
                CloseSocket();
            }
        }

        public async Task AsyncHandshake(X509Certificate2 certificate)
        {
            try
            {
                await _stream.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false);
            }
            catch (Exception ex)
            {
                Log.outException(ex);
                CloseSocket();
                return;
            }

            await AsyncRead();
        }

        public abstract Task ReadHandler(byte[] data, int receivedLength);

        public async Task AsyncWrite(byte[] data)
        {
            if (data == null || data.Length == 0 || !IsOpen())
                return;

            bool lockTaken = false;
            try
            {
                await _writeLock.WaitAsync();
                lockTaken = true;

                if (!IsOpen())
                    return;

                await _stream.WriteAsync(data, 0, data.Length);
            }
            catch (Exception ex)
            {
                if (Volatile.Read(ref _closed) == 0)
                    Log.outException(ex);
                CloseSocket();
            }
            finally
            {
                if (lockTaken)
                    _writeLock.Release();
            }
        }

        public void CloseSocket()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0)
                return;

            if (_socket != null)
            {
                try
                {
                    if (_socket.Connected)
                        _socket.Shutdown(SocketShutdown.Both);
                }
                catch (Exception ex)
                {
                    Log.Print(LogType.Network, $"SSLSocket.CloseSocket: {GetRemoteIpEndPoint()} errored when shutting down socket: {ex.Message}");
                }

                try
                {
                    _socket.Close();
                }
                catch (Exception ex)
                {
                    Log.Print(LogType.Network, $"SSLSocket.CloseSocket: {GetRemoteIpEndPoint()} errored when closing socket: {ex.Message}");
                }
            }

            try
            {
                OnClose();
            }
            catch (Exception ex)
            {
                Log.outException(ex);
            }
        }

        public virtual void OnClose() { Dispose(); }

        public bool IsOpen()
        {
            return Volatile.Read(ref _closed) == 0 && _socket != null && _socket.Connected;
        }

        public void SetNoDelay(bool enable)
        {
            _socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.NoDelay, enable);
        }
    }
}
