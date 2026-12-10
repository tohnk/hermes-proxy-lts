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
using System.Net.Sockets;
using System.Threading;

namespace Framework.Networking
{
    public interface ISocket
    {
        void Accept();
        bool Update();
        bool IsOpen();
        void CloseSocket();
    }

    public abstract class SocketBase : ISocket, IDisposable
    {
        Socket _socket;
        IPEndPoint _remoteIPEndPoint;

        SocketAsyncEventArgs receiveSocketAsyncEventArgsWithCallback;
        SocketAsyncEventArgs receiveSocketAsyncEventArgs;
        SocketReadCallback _readCallback;
        readonly object _sendLock = new();
        int _closed;
        int _disposed;

        public delegate void SocketReadCallback(SocketAsyncEventArgs args);

        protected SocketBase(Socket socket)
        {
            _socket = socket;
            _remoteIPEndPoint = (IPEndPoint)_socket.RemoteEndPoint;

            receiveSocketAsyncEventArgsWithCallback = new SocketAsyncEventArgs();
            receiveSocketAsyncEventArgsWithCallback.SetBuffer(new byte[0x4000], 0, 0x4000);
            receiveSocketAsyncEventArgsWithCallback.Completed += (sender, args) => ProcessCallbackReadAsync(args);

            receiveSocketAsyncEventArgs = new SocketAsyncEventArgs();
            receiveSocketAsyncEventArgs.SetBuffer(new byte[0x4000], 0, 0x4000);
            receiveSocketAsyncEventArgs.Completed += (sender, args) => ProcessReadAsync(args);
        }

        public virtual void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;

            try { receiveSocketAsyncEventArgsWithCallback?.Dispose(); } catch { }
            try { receiveSocketAsyncEventArgs?.Dispose(); } catch { }
            try { _socket?.Dispose(); } catch { }
        }

        public abstract void Accept();

        public virtual bool Update()
        {
            return IsOpen();
        }

        public IPEndPoint GetRemoteIpAddress()
        {
            return _remoteIPEndPoint;
        }

        public void AsyncReadWithCallback(SocketReadCallback callback)
        {
            if (!IsOpen() || callback == null)
                return;

            Volatile.Write(ref _readCallback, callback);
            try
            {
                receiveSocketAsyncEventArgsWithCallback.SetBuffer(0, 0x4000);
                if (!_socket.ReceiveAsync(receiveSocketAsyncEventArgsWithCallback))
                    ProcessCallbackReadAsync(receiveSocketAsyncEventArgsWithCallback);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Network, $"SocketBase.AsyncReadWithCallback: {GetRemoteIpAddress()} receive failed: {ex.Message}");
                CloseSocket();
            }
        }

        void ProcessCallbackReadAsync(SocketAsyncEventArgs args)
        {
            try
            {
                if (args.SocketError != SocketError.Success || args.BytesTransferred == 0)
                {
                    CloseSocket();
                    return;
                }

                var callback = Volatile.Read(ref _readCallback);
                callback?.Invoke(args);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Unhandled exception in socket callback for {GetRemoteIpAddress()}: {ex.Message}");
                Log.outException(ex);
                CloseSocket();
            }
        }

        public void AsyncRead()
        {
            if (!IsOpen())
                return;

            try
            {
                receiveSocketAsyncEventArgs.SetBuffer(0, 0x4000);
                if (!_socket.ReceiveAsync(receiveSocketAsyncEventArgs))
                    ProcessReadAsync(receiveSocketAsyncEventArgs);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Network, $"SocketBase.AsyncRead: {GetRemoteIpAddress()} receive failed: {ex.Message}");
                CloseSocket();
            }
        }

        void ProcessReadAsync(SocketAsyncEventArgs args)
        {
            try
            {
                if (args.SocketError != SocketError.Success)
                {
                    CloseSocket();
                    return;
                }

                if (args.BytesTransferred == 0)
                {
                    CloseSocket();
                    return;
                }

                ReadHandler(args);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Unhandled exception in socket read handler for {GetRemoteIpAddress()}: {ex.Message}");
                Log.outException(ex);
                CloseSocket();
            }
        }

        public abstract void ReadHandler(SocketAsyncEventArgs args);

        public void AsyncWrite(byte[] data)
        {
            if (data == null || data.Length == 0 || !IsOpen())
                return;

            try
            {
                lock (_sendLock)
                {
                    if (!IsOpen())
                        return;

                    int totalSent = 0;
                    while (totalSent < data.Length)
                    {
                        int sent = _socket.Send(data, totalSent, data.Length - totalSent, SocketFlags.None);
                        if (sent <= 0)
                        {
                            CloseSocket();
                            return;
                        }
                        totalSent += sent;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Network, $"SocketBase.AsyncWrite: {GetRemoteIpAddress()} send failed: {ex.Message}");
                CloseSocket();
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
                    Log.Print(LogType.Network, $"WorldSocket.CloseSocket: {GetRemoteIpAddress()} errored when shutting down socket: {ex.Message}");
                }

                try
                {
                    _socket.Close();
                }
                catch (Exception ex)
                {
                    Log.Print(LogType.Network, $"WorldSocket.CloseSocket: {GetRemoteIpAddress()} errored when closing socket: {ex.Message}");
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
