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

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Framework.Web
{
    public class HttpHeader
    {
        public string Method { get; set; }
        public string Path { get; set; }
        public string Type { get; set; }
        public string Host { get; set; }
        public string DeviceId { get; set; }
        public string ContentType { get; set; }
        public int ContentLength { get; set; }
        public string AcceptLanguage { get; set; }
        public string Accept { get; set; }
        public string UserAgent { get; set; }
        public string Content { get; set; }
    }

    public enum HttpCode
    {
        Ok = 200,
        BadRequest = 400,
        NotFound = 404,
        InternalServerError = 500
    }

    public class HttpHelper
    {
        public static byte[] CreateResponse(HttpCode httpCode, string content, bool closeConnection = false)
        {
            byte[] bodyBytes = Encoding.UTF8.GetBytes(content ?? string.Empty);

            var sb = new StringBuilder();
            sb.Append($"HTTP/1.1 {(int)httpCode} {httpCode}\r\n");
            sb.Append($"Content-Length: {bodyBytes.Length}\r\n");

            if (closeConnection)
                sb.Append("Connection: close\r\n");

            sb.Append("Content-Type: application/json;charset=UTF-8\r\n");
            sb.Append("\r\n");

            byte[] headerBytes = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] response = new byte[headerBytes.Length + bodyBytes.Length];
            Buffer.BlockCopy(headerBytes, 0, response, 0, headerBytes.Length);
            Buffer.BlockCopy(bodyBytes, 0, response, headerBytes.Length, bodyBytes.Length);
            return response;
        }

        public static HttpHeader ParseRequest(byte[] data, int length)
        {
            if (data == null || length <= 0 || length > data.Length)
                return null;

            string raw = Encoding.UTF8.GetString(data, 0, length);
            int headerEndIndex = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            int separatorLength = 4;
            if (headerEndIndex < 0)
            {
                headerEndIndex = raw.IndexOf("\n\n", StringComparison.Ordinal);
                separatorLength = 2;
            }

            string headerSection = headerEndIndex >= 0 ? raw.Substring(0, headerEndIndex) : raw;
            string bodySection = headerEndIndex >= 0 ? raw.Substring(headerEndIndex + separatorLength) : string.Empty;

            var lines = headerSection.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
            if (lines.Length == 0 || string.IsNullOrWhiteSpace(lines[0]))
                return null;

            var requestLine = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (requestLine.Length != 3)
                return null;

            var header = new HttpHeader
            {
                Method = requestLine[0],
                Path = requestLine[1],
                Type = requestLine[2],
                Content = bodySection
            };

            var headerValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (string.IsNullOrEmpty(line))
                    break;

                int colon = line.IndexOf(':');
                if (colon <= 0)
                    continue;

                string key = line.Substring(0, colon).Trim().Replace("-", "");
                string value = line.Substring(colon + 1).Trim();
                headerValues[key] = value;
            }

            if (headerValues.TryGetValue("Host", out var host))
                header.Host = host;
            if (headerValues.TryGetValue("DeviceId", out var deviceId))
                header.DeviceId = deviceId;
            if (headerValues.TryGetValue("ContentType", out var contentType))
                header.ContentType = contentType;
            if (headerValues.TryGetValue("ContentLength", out var contentLengthStr))
            {
                if (!int.TryParse(contentLengthStr, out int parsedLength) || parsedLength < 0)
                    return null;
                header.ContentLength = parsedLength;
            }
            if (headerValues.TryGetValue("AcceptLanguage", out var acceptLang))
                header.AcceptLanguage = acceptLang;
            if (headerValues.TryGetValue("Accept", out var accept))
                header.Accept = accept;
            if (headerValues.TryGetValue("UserAgent", out var userAgent))
                header.UserAgent = userAgent;

            return header;
        }
    }
}
