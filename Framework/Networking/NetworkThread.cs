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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;

namespace Framework.Networking
{
    public class NetworkThread<TSocketType> where TSocketType : ISocket
    {
        int _connections;
        volatile bool _stopped;

        Thread _thread;

        List<TSocketType> _Sockets = new List<TSocketType>();
        ConcurrentQueue<TSocketType> _newSockets = new ConcurrentQueue<TSocketType>();

        public void Stop()
        {
            _stopped = true;
        }

        public bool Start()
        {
            if (_thread != null)
                return false;

            _thread = new Thread(Run);
            _thread.Start();
            return true;
        }

        public void Wait()
        {
            _thread?.Join();
            _thread = null;
        }

        public int GetConnectionCount()
        {
            return Volatile.Read(ref _connections);
        }

        public virtual void AddSocket(TSocketType sock)
        {
            Interlocked.Increment(ref _connections);
            _newSockets.Enqueue(sock);
            SocketAdded(sock);
        }

        protected virtual void SocketAdded(TSocketType sock) { }

        protected virtual void SocketRemoved(TSocketType sock) { }

        void AddNewSockets()
        {
            while (_newSockets.TryDequeue(out var socket))
            {
                if (!socket.IsOpen())
                {
                    SocketRemoved(socket);
                    Interlocked.Decrement(ref _connections);
                }
                else
                    _Sockets.Add(socket);
            }
        }

        void Run()
        {
            Log.Print(LogType.Network, "Network Thread Starting");

            int sleepTime = 10;
            while (!_stopped)
            {
                Thread.Sleep(sleepTime);

                uint tickStart = Time.GetMSTime();

                try
                {
                    AddNewSockets();

                    for (int i = _Sockets.Count - 1; i >= 0; --i)
                    {
                        TSocketType socket = _Sockets[i];
                        bool alive = false;
                        try
                        {
                            alive = socket.Update();
                        }
                        catch (Exception ex)
                        {
                            Log.outException(ex);
                        }

                        if (!alive)
                        {
                            if (socket.IsOpen())
                                socket.CloseSocket();

                            SocketRemoved(socket);

                            Interlocked.Decrement(ref _connections);
                            _Sockets.RemoveAt(i);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.outException(ex);
                }

                uint diff = Time.GetMSTimeDiffToNow(tickStart);
                sleepTime = (int)(diff > 10 ? 0 : 10 - diff);
            }

            Log.Print(LogType.Network, "Network Thread exits");
            while (_newSockets.TryDequeue(out _)) { }
            _Sockets.Clear();
        }
    }
}
