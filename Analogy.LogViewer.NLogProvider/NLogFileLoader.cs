using Analogy.Interfaces;
using Analogy.Interfaces.DataTypes;
using CsvHelper;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Analogy.LogViewer.NLogProvider
{
    public class NLogFileLoader
    {
        private LogParserSettings logFileSettings;
        public NLogFileLoader(LogParserSettings logFileSettings)
        {
            this.logFileSettings = logFileSettings;
        }

        public async Task<IEnumerable<IAnalogyLogMessage>> Process(string fileName, CancellationToken token,
            ILogMessageCreatedHandler messagesHandler)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                AnalogyLogMessage empty = new($"File is null or empty. Aborting.",
                    AnalogyLogLevel.Critical, AnalogyLogClass.General, "Analogy", "None")
                {
                    Source = "Analogy",
                    Module = System.Diagnostics.Process.GetCurrentProcess().ProcessName,
                };
                messagesHandler.AppendMessage(empty, Utils.GetFileNameAsDataSource(fileName));
                return new List<AnalogyLogMessage> { empty };
            }

            if (!logFileSettings.CanOpenFile(fileName))
            {
                AnalogyLogMessage empty = new AnalogyLogMessage(
                    $"File {fileName} Is not supported or not configured correctly in the windows settings",
                    AnalogyLogLevel.Critical, AnalogyLogClass.General, "Analogy", "None")
                {
                    Source = "Analogy",
                    Module = System.Diagnostics.Process.GetCurrentProcess().ProcessName,
                };
                messagesHandler.AppendMessage(empty, Utils.GetFileNameAsDataSource(fileName));
                return new List<AnalogyLogMessage> { empty };
            }

            List<IAnalogyLogMessage> messages = new();
            try
            {
                using var csv = CreateCsvReader(fileName);
                Dictionary<AnalogyLogMessagePropertyName, int> mappedColumns = logFileSettings.Maps
                    .GroupBy(pair => pair.Value)
                    .ToDictionary(group => group.Key, group => group.First().Key);
                IAnalogyLogMessage? previousEntry = null;
                while (csv.Read())
                {
                    try
                    {
                        ElasticRowRecord record = ReadRecord(csv, mappedColumns);
                        IAnalogyLogMessage entry = ParseMessage(record);
                        entry.RawText = csv.RawRecord.ToString();
                        if (string.IsNullOrEmpty(entry.Text) && previousEntry is not null)
                        {
                            previousEntry.Text += Environment.NewLine + entry.RawText;
                        }
                        else
                        {
                            if (previousEntry is not null)
                            {
                                messagesHandler.AppendMessage(previousEntry, fileName);
                                messages.Add(previousEntry);
                            }
                            previousEntry = entry;
                        }
                    }
                    catch (Exception e)
                    {
                        AnalogyErrorMessage err = new AnalogyErrorMessage("Error Decrypting: " + e);
                        messagesHandler.AppendMessage(err, "Analogy");
                        messages.Add(err);
                    }
                }
                if (previousEntry is not null)
                {
                    messagesHandler.AppendMessage(previousEntry, fileName);
                    messages.Add(previousEntry);
                }
            }
            catch (Exception e)
            {
                AnalogyErrorMessage err = new AnalogyErrorMessage("Error Decrypting: " + e);
                messagesHandler.AppendMessage(err, "Analogy");
                messages.Add(err);
            }
            return messages;
        }

        private IAnalogyLogMessage ParseMessage(ElasticRowRecord record)
        {
            var m = new AnalogyLogMessage()
            {
                Text = record.Text,
                MachineName = record.MachineName,
                User = record.User,
                Module = record.ProcessName,
                Source = "",
                ThreadId = int.TryParse(record.ThreadId, NumberStyles.Any, new CultureInfo("en-US"), out var ti) ? ti : -1,
                ProcessId = int.TryParse(record.ProcessId, NumberStyles.Any, new CultureInfo("en-US"), out var pi) ? pi : -1,
                Level = AnalogyLogMessage.ParseLogLevelFromString(record.LogLevel),
                Date = ParseDateTime(record.Timestamp),
                LineNumber = long.TryParse(record.LineNumber, NumberStyles.Any, new CultureInfo("en-US"), out var ln) ? ln : -1,
                MethodName = record.MethodName,
                RawTextType = AnalogyRowTextType.None,
            };
            return m;
        }

        private DateTimeOffset ParseDateTime(string timestamp)
        {
            if (DateTimeOffset.TryParse(timestamp, out var time))
            {
                return time;
            }

            if (DateTimeOffset.TryParseExact(timestamp, logFileSettings.DateTimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var formatted))
            {
                return formatted;
            }
            return DateTimeOffset.Now;
        }

        private CsvReader CreateCsvReader(string fileName)
        {
            if (string.IsNullOrEmpty(logFileSettings.Splitter))
            {
                return CsvReader.Create(new StreamReader(fileName), new CsvReaderOptions
                {
                    FormatProvider = CultureInfo.InvariantCulture,
                    HasHeader = true,
                    MissingField = CsvMissingFieldHandling.ReturnEmpty,
                }, false);
            }
            if (logFileSettings.Splitter.Length == 1)
            {
                return CsvReader.Create(new StreamReader(fileName), new CsvReaderOptions
                {
                    FormatProvider = CultureInfo.InvariantCulture,
                    HasHeader = true,
                    MissingField = CsvMissingFieldHandling.ReturnEmpty,
                    Separator = logFileSettings.Splitter[0],
                }, false);
            }
            return CsvReader.Create(new CsvSeparatorStream(File.OpenRead(fileName), logFileSettings.Splitter), new CsvReaderOptions
            {
                FormatProvider = CultureInfo.InvariantCulture,
                HasHeader = true,
                MissingField = CsvMissingFieldHandling.ReturnEmpty,
            }, false);
        }

        private static ElasticRowRecord ReadRecord(CsvReader csv, IReadOnlyDictionary<AnalogyLogMessagePropertyName, int> mappedColumns)
        {
            string ReadField(AnalogyLogMessagePropertyName property) => mappedColumns.TryGetValue(property, out int index)
                ? csv.GetString(index) ?? string.Empty
                : string.Empty;
            return new ElasticRowRecord
            {
                Timestamp = ReadField(AnalogyLogMessagePropertyName.Date),
                MachineName = ReadField(AnalogyLogMessagePropertyName.MachineName),
                LogLevel = ReadField(AnalogyLogMessagePropertyName.Level),
                Text = ReadField(AnalogyLogMessagePropertyName.Text),
                User = ReadField(AnalogyLogMessagePropertyName.User),
                ThreadId = ReadField(AnalogyLogMessagePropertyName.ThreadId),
                ProcessId = ReadField(AnalogyLogMessagePropertyName.ProcessId),
                ProcessName = ReadField(AnalogyLogMessagePropertyName.Module),
                MethodName = ReadField(AnalogyLogMessagePropertyName.MethodName),
                LineNumber = ReadField(AnalogyLogMessagePropertyName.LineNumber),
                FileName = ReadField(AnalogyLogMessagePropertyName.FileName),
            };
        }
    }

    public class ElasticRowRecord
    {
        public string Timestamp { get; set; } = string.Empty;
        public string MachineName { get; set; } = string.Empty;
        public string LogLevel { get; set; } = string.Empty;
        public string Text { get; set; } = string.Empty;
        public string User { get; set; } = string.Empty;
        public string ThreadId { get; set; } = string.Empty;
        public string ProcessId { get; set; } = string.Empty;
        public string ProcessName { get; set; } = string.Empty;
        public string MethodName { get; set; } = string.Empty;
        public string LineNumber { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
    }
}