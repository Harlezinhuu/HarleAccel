// HarleAccel — Criado por Harle. (c) 2026.
// Pode modificar e redistribuir mantendo os creditos e deixando claro que e baseado no HarleAccel. Ver LICENSE.
// https://github.com/Harlezinhuu/HarleAccel

using System;
using System.IO;

namespace HarleAccel.Core
{
    /// <summary>
    /// Guarda os erros inesperados em %AppData%\HarleAccel\crash.log (só no PC da pessoa, nada é enviado).
    /// Serve para quem testa mandar o arquivo quando algo der errado.
    /// </summary>
    public static class CrashLog
    {
        public static string FilePath => Path.Combine(AppState.Folder, "crash.log");

        public static void Write(Exception? ex, string where)
        {
            if (ex == null) return;
            try
            {
                Directory.CreateDirectory(AppState.Folder);
                // não deixa o arquivo crescer sem limite
                if (File.Exists(FilePath) && new FileInfo(FilePath).Length > 256 * 1024)
                    File.Move(FilePath, FilePath + ".old", true);
                File.AppendAllText(FilePath,
                    $"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} · v{UpdateChecker.CurrentVersion} · {where} · {Environment.OSVersion}\n{ex}\n\n");
            }
            catch { /* registrar erro nunca pode causar outro erro */ }
        }
    }
}
