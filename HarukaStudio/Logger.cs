using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace HarukaStudio
{
    public static class Logger
    {
        private static bool _fileLogging;
        private static int errorCount;
        public static int ErrorCount => Volatile.Read(ref errorCount);
        [ThreadStatic] private static int threadErrors;
        internal static int CurrentThreadErrors => threadErrors;

        public static ILogger Default = new DummyLogger();
        public static ILogger File;

        public static bool Silent { get; set; }
        public static LoggerEvent Flags { get; set; }
        public static string FileName { private get; set; } = "log.txt";

        public static bool FileLogging
        {
            get => _fileLogging;
            set
            {
                _fileLogging = value;
                if (_fileLogging)
                {
                    try
                    {
                        File = new FileLogger(FileName);
                    }
                    catch
                    {
                        _fileLogging = false;
                        Error("log file is already in use, disabling...");
                        return;
                    }
                }
                else
                {
                    ((FileLogger)File)?.Dispose();
                    File = null;
                }
            }
        }

        private static bool VerboseEnabled => !Silent && (Flags & LoggerEvent.Verbose) != 0;

        [InterpolatedStringHandler]
        public ref struct VerboseMessage
        {
            private DefaultInterpolatedStringHandler builder;
            internal readonly bool Enabled;

            public VerboseMessage(int literalLength, int formattedCount, out bool shouldAppend)
            {
                Enabled = shouldAppend = VerboseEnabled;
                builder = Enabled ? new(literalLength, formattedCount) : default;
            }

            public void AppendLiteral(string value) => builder.AppendLiteral(value);
            public void AppendFormatted<T>(T value, string format = null) => builder.AppendFormatted(value, format);
            public void AppendFormatted<T>(T value, int alignment, string format = null) => builder.AppendFormatted(value, alignment, format);
            internal string GetText() => builder.ToStringAndClear();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Verbose(ref VerboseMessage message)
        {
            if (message.Enabled) WriteVerbose(message.GetText());
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Verbose(string message)
        {
            if (VerboseEnabled) WriteVerbose(message);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WriteVerbose(string message)
        {
            try
            {
                var callerMethod = new StackFrame(2).GetMethod();
                var callerMethodClass = callerMethod.ReflectedType.Name;
                if (!string.IsNullOrEmpty(callerMethodClass))
                {
                    message = $"[{callerMethodClass}] {message}";
                }
            }
            catch (Exception) { }
            if (FileLogging) File.Log(LoggerEvent.Verbose, message);
            Default.Log(LoggerEvent.Verbose, message);
        }
        public static void Debug(string message)
        {
            if (!Flags.HasFlag(LoggerEvent.Debug) || Silent)
                return;

            if (FileLogging) File.Log(LoggerEvent.Debug, message);
            Default.Log(LoggerEvent.Debug, message);
        }
        public static void Info(string message)
        {
            if (!Flags.HasFlag(LoggerEvent.Info) || Silent)
                return;

            if (FileLogging) File.Log(LoggerEvent.Info, message);
            Default.Log(LoggerEvent.Info, message);
        }
        public static void Warning(string message)
        {
            if (!Flags.HasFlag(LoggerEvent.Warning) || Silent)
                return;

            if (FileLogging) File.Log(LoggerEvent.Warning, message);
            Default.Log(LoggerEvent.Warning, message);
        }
        public static void Error(string message)
        {
            threadErrors++;
            Interlocked.Increment(ref errorCount);
            if (!Flags.HasFlag(LoggerEvent.Error) || Silent)
                return;

            if (FileLogging) File.Log(LoggerEvent.Error, message);
            Default.Log(LoggerEvent.Error, message);
        }

        public static void Error(string message, Exception e)
        {
            threadErrors++;
            Interlocked.Increment(ref errorCount);
            if (!Flags.HasFlag(LoggerEvent.Error) || Silent)
                return;

            var sb = new StringBuilder();
            sb.AppendLine(message);
            sb.AppendLine(e.ToString());

            message = sb.ToString();
            if (FileLogging) File.Log(LoggerEvent.Error, message);
            Default.Log(LoggerEvent.Error, message);
        }
    }
}
