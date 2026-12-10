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

using Framework.Constants;
using Framework.Networking;
using Framework.Realm;
using System;
using System.Net;

public class Realm : IEquatable<Realm>
{
    public void SetName(string name)
    {
        Name = name;
        NormalizedName = name?.Replace(" ", "");
    }

    public IPEndPoint GetAddressForClient(IPAddress clientAddr)
    {
        IPAddress realmIp;

        if (clientAddr != null && IPAddress.IsLoopback(clientAddr))
            realmIp = IPAddress.Loopback;
        else
            realmIp = NetworkUtils.ResolveOrDirectIPv64(Framework.Settings.ExternalAddress);

        IPEndPoint endpoint = new IPEndPoint(realmIp, Framework.Settings.RealmPort);

        // Return external IP
        return endpoint;
    }

    public uint GetConfigId()
    {
        return ConfigIdByType[Type];
    }

    uint[] ConfigIdByType =
    {
        1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14
    };

    public override bool Equals(object obj)
    {
        return obj is Realm other && Equals(other);
    }

    public bool Equals(Realm other)
    {
        if (other == null)
            return false;

        return string.Equals(other.ExternalAddress, ExternalAddress, StringComparison.Ordinal)
            && other.Port == Port
            && string.Equals(other.Name, Name, StringComparison.Ordinal)
            && other.Type == Type
            && other.Flags == Flags
            && other.CharacterCount == CharacterCount
            && other.Timezone == Timezone
            && other.PopulationLevel == PopulationLevel;
    }

    public override int GetHashCode()
    {
        return new { ExternalAddress, Port, Name, Type, Flags, CharacterCount, Timezone, PopulationLevel }.GetHashCode();
    }

    public RealmId Id;
    public uint Build;
    public string ExternalAddress;
    public ushort Port;
    public string Name;
    public string NormalizedName;
    public byte Type;
    public RealmFlags Flags;
    public byte CharacterCount;
    public byte Timezone;
    public float PopulationLevel;
}
