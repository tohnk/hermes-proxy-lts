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
using System.Threading.Tasks;

namespace Framework.Networking
{
    public delegate void SocketAcceptDelegate(Socket newSocket);

    public class AsyncAcceptor
    {
        TcpListener _listener;
        volatile bool _closed;

        public bool IsListening => !_closed;

        public bool Start(string ip, int port)
        {
            IPAddress bindIP;
            if (!IPAddress.TryParse(ip, out bindIP))
            {
                Log.Print(LogType.Error, $"Server can't be started: Invalid IP-Address: {ip}");
                return false;
            }

            try
            {
                _closed = false;
                _listener = new TcpListener(bindIP, port);
                _listener.Start();
            }
            catch (SocketException ex)
            {
                Log.outException(ex);
                return false;
            }

            return true;
        }

        public void AsyncAcceptSocket(SocketAcceptDelegate mgrHandler)
        {
            _ = AcceptLoopAsync(socket => mgrHandler(socket));
        }

        public void AsyncAccept<T>() where T : ISocket
        {
            _ = AcceptLoopAsync(socket =>
            {
                T newSocket = (T)Activator.CreateInstance(typeof(T), socket);
                newSocket.Accept();
            });
        }

        async Task AcceptLoopAsync(Action<Socket> onAccept)
        {
            while (!_closed)
            {
                Socket socket = null;
                try
                {
                    socket = await _listener.AcceptSocketAsync();
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (_closed)
                        break;

                    Log.Print(LogType.Network, $"AsyncAcceptor transient accept error: {ex.Message}");
                    await Task.Delay(50);
                    continue;
                }
                catch (Exception ex)
                {
                    if (_closed)
                        break;

                    Log.outException(ex);
                    await Task.Delay(50);
                    continue;
                }

                if (socket == null)
                    continue;

                try
                {
                    onAccept(socket);
                }
                catch (Exception ex)
                {
                    Log.outException(ex);
                    try { socket.Dispose(); } catch { }
                }
            }
        }

        public void Close()
        {
            if (_closed)
                return;

            _closed = true;
            try
            {
                _listener?.Stop();
            }
            catch (Exception ex)
            {
                Log.outException(ex);
            }
        }
    }
}
