using System.IO;
using System.Text;

namespace ChartAnalysis.Services;

/// <summary>
/// Writes a small JSON settings file atomically: the new content goes to a
/// temporary file in the same directory and is then swapped in, so a crash
/// or power loss mid-write can never leave a truncated settings file behind
/// (the previous file stays intact until the swap, and the previous content
/// is kept as a ".bak" sidecar only for the duration of the replace).
/// </summary>
internal static class AtomicJsonFile {
  public static void WriteAllText (string path, string contents) {
    var directory = Path.GetDirectoryName (path);
    if (!string.IsNullOrEmpty (directory)) {
      Directory.CreateDirectory (directory);
    }

    var tempPath = Path.Combine (
      string.IsNullOrEmpty (directory) ? "." : directory,
      "." + Path.GetFileName (path) + "." + Guid.NewGuid ().ToString ("N") + ".tmp");

    try {
      File.WriteAllText (tempPath, contents, new UTF8Encoding (encoderShouldEmitUTF8Identifier: false));

      if (File.Exists (path)) {
        // File.Replace swaps atomically on the same volume; the backup copy
        // returned to the caller is discarded once the swap succeeds.
        var backupPath = tempPath + ".bak";
        try {
          File.Replace (tempPath, path, backupPath);
        }
        finally {
          TryDelete (backupPath);
        }
      }
      else {
        File.Move (tempPath, path);
      }
    }
    finally {
      TryDelete (tempPath);
    }
  }

  private static void TryDelete (string path) {
    try {
      if (File.Exists (path)) File.Delete (path);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // Best effort: a leftover temp file must not fail the save itself.
    }
  }
}
