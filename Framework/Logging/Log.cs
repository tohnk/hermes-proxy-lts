#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace Framework.Logging
{
    public enum LogType
    {
        Server,
        Network,
        Debug,
        Error,
        Warn,
        Storage
    }

    public enum LogNetDir // Network direction
    {
        C2P, // C>P S
        P2S, // C P>S
        S2P, // C P<S
        P2C, // C<P S
    }

    public static class Log
    {
        private const int MaxLogQueueSize = 4096;

        static readonly Dictionary<LogType, (ConsoleColor Color, string Type)> LogToColorType = new()
        {
            { LogType.Debug,    (ConsoleColor.DarkBlue, " Debug   ") },
            { LogType.Server,   (ConsoleColor.Blue,     " Server  ") },
            { LogType.Network,  (ConsoleColor.Green,    " Network ") },
            { LogType.Error,    (ConsoleColor.Red,      " Error   ") },
            { LogType.Warn,     (ConsoleColor.Yellow,   " Warning ") },
            { LogType.Storage,  (ConsoleColor.Cyan,     " Storage ") },
        };

        static readonly BlockingCollection<(LogType Type, string Message)> logQueue = new(MaxLogQueueSize);
        static readonly object _startLock = new();
        static readonly object _consoleLock = new();
        private static Thread? _logOutputThread = null;
        private static volatile bool _debugLogEnabled;
        private static long _droppedMessages;

        public static bool IsLogging => Volatile.Read(ref _logOutputThread) != null && !logQueue.IsCompleted;
        public static long DroppedMessages => Interlocked.Read(ref _droppedMessages);

        public static bool DebugLogEnabled
        {
            get => _debugLogEnabled;
            set => _debugLogEnabled = value;
        }

        /// <summary>
        /// Start the logging Thread and take logs out of the <see cref="BlockingCollection{T}"/>
        /// </summary>
        public static void Start()
        {
            lock (_startLock)
            {
                if (_logOutputThread == null)
                {
                    var thread = new Thread(() =>
                    {
                        foreach (var msg in logQueue.GetConsumingEnumerable())
                        {
                            try
                            {
                                PrintInternalDirectly(msg.Type, msg.Message);
                            }
                            catch
                            {
                                // Never crash the proxy process due to broken stdout/console I/O.
                            }
                        }
                    });

                    thread.IsBackground = true;
                    thread.Start();
                    _logOutputThread = thread;
                }
            }
        }

        private static void PrintInternalDirectly(LogType type, string text)
        {
            if (type == LogType.Debug && !_debugLogEnabled)
                return;

            if (!LogToColorType.TryGetValue(type, out var style))
                style = (ConsoleColor.Gray, " Unknown ");

            lock (_consoleLock)
            {
#if DEBUG
                Console.Write($"{DateTime.Now:HH:mm:ss.ff} | "); // This function is directly called in DEBUG, so our timesstamps can also be a more precise
#else
                Console.Write($"{DateTime.Now:HH:mm:ss} | ");
#endif
                Console.ForegroundColor = style.Color;
                Console.Write(style.Type);
                Console.ResetColor();

                Console.WriteLine($"| {text}");
            }
        }

        internal static string SanitizeMessage(string? raw)
        {
            if (string.IsNullOrEmpty(raw))
                return string.Empty;

            bool needsSanitization = false;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c < 0x20 || c == 0x7F || (c >= 0x80 && c <= 0x9F))
                {
                    needsSanitization = true;
                    break;
                }
            }

            if (!needsSanitization)
                return raw;

            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (c == '\r')
                    sb.Append("\\r");
                else if (c == '\n')
                    sb.Append("\\n");
                else if (c == '\t')
                    sb.Append(' ');
                else if (c < 0x20 || c == 0x7F || (c >= 0x80 && c <= 0x9F))
                    sb.Append($"\\x{(int)c:X2}");
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }

        public static void Print(LogType type, object? text, [CallerMemberName] string method = "", [CallerFilePath] string path = "")
        {
            if (type == LogType.Debug && !_debugLogEnabled)
                return;

            string safeText = SanitizeMessage(text?.ToString());
            string formattedText = $"{FormatCaller(method, path)} | {safeText}";
#if DEBUG
            // Fastpath when using breakpoints we want to see the log results immediately
            if (Debugger.IsAttached)
            {
                try
                {
                    PrintInternalDirectly(type, formattedText);
                }
                catch
                {
                    // Ignore console output failures.
                }
                return;
            }
#endif
            if (!logQueue.TryAdd((type, formattedText)))
                Interlocked.Increment(ref _droppedMessages);
        }

        public static void PrintNet(LogType type, LogNetDir netDirection, object? text, [CallerMemberName] string method = "", [CallerFilePath] string path = "")
        {
            if (type == LogType.Debug && !_debugLogEnabled)
                return;

            string directionText = netDirection switch
            {
                LogNetDir.C2P => "C>P S",
                LogNetDir.P2S => "C P>S",
                LogNetDir.S2P => "C P<S",
                LogNetDir.P2C => "C<P S",
                _ => "?????",
            };
            Print(type, $"{directionText} | {text}", method, path);
        }

        public static void outException(Exception? err, [CallerMemberName] string method = "", [CallerFilePath] string path = "")
        {
            if (err == null)
                return;

            foreach (var line in err.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                Print(LogType.Error, line, method, path);
        }

        private static string FormatCaller(string method, string path)
        {
            var fileName = Path.GetFileNameWithoutExtension(path) ?? string.Empty;
            return fileName.PadRight(15, ' ');
        }
    }
}
