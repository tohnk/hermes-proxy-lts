// Copyright (c) CypherCore <http://github.com/CypherCore> All rights reserved.
// Licensed under the GNU GENERAL PUBLIC LICENSE. See LICENSE file in the project root for full license information.

using HermesProxy;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace BNetServer
{
    public static class BnetSessionTicketStorage
    {
        public static ConcurrentDictionary<string, GlobalSessionData> SessionsByName = new();
        public static ConcurrentDictionary<string, GlobalSessionData> SessionsByTicket = new();
        public static ConcurrentDictionary<ulong, GlobalSessionData> SessionsByKey = new();

        public static void AddNewSessionByName(string name, GlobalSessionData session)
        {
            if (string.IsNullOrEmpty(name) || session == null)
                return;

            GlobalSessionData previous = null;
            SessionsByName.AddOrUpdate(name, session, (_, existing) =>
            {
                previous = existing;
                return session;
            });

            if (previous != null && !ReferenceEquals(previous, session))
                previous.OnDisconnect();
        }

        public static void AddNewSessionByTicket(string loginTicket, GlobalSessionData session)
        {
            if (string.IsNullOrEmpty(loginTicket) || session == null)
                return;

            GlobalSessionData previous = null;
            SessionsByTicket.AddOrUpdate(loginTicket, session, (_, existing) =>
            {
                previous = existing;
                return session;
            });

            if (previous != null && !ReferenceEquals(previous, session))
                previous.OnDisconnect();
        }

        public static void AddNewSessionByKey(ulong connectKey, GlobalSessionData session)
        {
            if (session == null)
                return;

            GlobalSessionData previous = null;
            SessionsByKey.AddOrUpdate(connectKey, session, (_, existing) =>
            {
                previous = existing;
                return session;
            });

            if (previous != null && !ReferenceEquals(previous, session))
                previous.OnDisconnect();
        }

        public static bool TryConsumeSessionByTicket(string loginTicket, out GlobalSessionData session)
        {
            session = null;
            if (string.IsNullOrEmpty(loginTicket))
                return false;

            return SessionsByTicket.TryRemove(loginTicket, out session);
        }

        public static bool TryConsumeSessionByKey(ulong connectKey, out GlobalSessionData session)
        {
            return SessionsByKey.TryRemove(connectKey, out session);
        }

        public static void RemoveSession(GlobalSessionData session)
        {
            if (session == null)
                return;

            if (!string.IsNullOrEmpty(session.Username))
                SessionsByName.TryRemove(new KeyValuePair<string, GlobalSessionData>(session.Username, session));

            if (!string.IsNullOrEmpty(session.LoginTicket))
                SessionsByTicket.TryRemove(new KeyValuePair<string, GlobalSessionData>(session.LoginTicket, session));

            foreach (var kv in SessionsByKey)
            {
                if (ReferenceEquals(kv.Value, session))
                    SessionsByKey.TryRemove(kv);
            }
        }
    }
}
