using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace AutoVPNConnect {

  //connection history as plain text: one event per line with a local time, a level, an event name and name=value fields
  //logging must never break reconnecting: every failure here is swallowed
  static class ConnectionLog {

    private const long MaxBytes = 1024 * 1024; //then rotated to a single .1 backup

    private static readonly object writeLock = new object();

    public static string FilePath { get; } = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
      "AutoVPNConnect", "connection.log");

    public static void Info(string eventName, object fields = null) => Write("info", eventName, fields);
    public static void Warning(string eventName, object fields = null) => Write("warning", eventName, fields);
    public static void Error(string eventName, object fields = null) => Write("error", eventName, fields);

    private static void Write(string level, string eventName, object fields) {
      try {
        var entry = new StringBuilder(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
          .Append(' ').Append(level.ToUpperInvariant())
          .Append(' ').Append(eventName);
        if (fields != null) {
          foreach (var property in fields.GetType().GetProperties()) {
            var value = property.GetValue(fields);
            if (value != null)
              entry.Append(' ').Append(property.Name).Append('=').Append(Format(value));
          }
        }
        var line = entry.AppendLine().ToString();

        lock (writeLock) {
          Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
          var file = new FileInfo(FilePath);
          if (file.Exists && file.Length > MaxBytes) {
            var backup = Path.ChangeExtension(FilePath, ".1.log");
            File.Delete(backup);
            File.Move(FilePath, backup);
          }
          File.AppendAllText(FilePath, line, new UTF8Encoding(false));
        }
      }
      catch {
        //a full disk or a locked file must not break reconnecting
      }
    }

    //keeps an event on one line and a value with spaces distinguishable from the next field
    private static string Format(object value) {
      var text = Convert.ToString(value, CultureInfo.InvariantCulture).Replace("\r", "").Replace('\n', ' ');
      return text.IndexOf(' ') < 0 ? text : '"' + text + '"';
    }
  }
}
