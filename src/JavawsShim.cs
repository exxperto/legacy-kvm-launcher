using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Xml;

/// <summary>
/// Замена javaws.exe для Java iKVM от ATEN (в составе бандла iKVM).
///
/// Клиент iKVM на первом этапе поднимает stunnel и через нативные вызовы
/// запускает "javaws.exe" со сгенерированным restart.jnlp, чтобы открыть окно
/// KVM. Настоящий Web Start не нужен (Pack200, PermSize, отсутствие JNLP-контекста),
/// поэтому шим читает аргументы из JNLP и стартует tw.com.aten.ikvm.KVMMain
/// напрямую на Java 8 из бандла.
///
/// Раскладка: iKVM\iKVM Launcher.exe, iKVM\jre8\..., iKVM\data\{jars,tools,native,shim}
/// </summary>
internal static class JavawsShim
{
    private static string _baseDir;

    private static void Note(string s)
    {
        try
        {
            File.AppendAllText(Path.Combine(_baseDir, "javaws-shim.log"),
                               DateTime.Now.ToString("HH:mm:ss") + " " + s + "\r\n");
        }
        catch { }
    }

    private static int Main(string[] args)
    {
        _baseDir = AppDomain.CurrentDomain.BaseDirectory;
        try
        {
            var dataDir = Path.GetFullPath(Path.Combine(_baseDir, ".."));
            var bundleDir = Path.GetFullPath(Path.Combine(dataDir, ".."));

            Note("shim args: " + string.Join(" | ", args));

            string jnlp = null;
            foreach (var a in args)
            {
                if (a.EndsWith(".jnlp", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) { jnlp = a; break; }
            }
            if (jnlp == null)
            {
                foreach (var a in args)
                {
                    if (File.Exists(a)) { jnlp = a; break; }
                }
            }
            if (jnlp == null)
            {
                Note("no jnlp argument found");
                return 2;
            }
            Note("jnlp: " + jnlp);

            var doc = new XmlDocument();
            doc.Load(jnlp);

            var mainNode = doc.SelectSingleNode("//application-desc/@main-class");
            if (mainNode == null)
            {
                Note("no main-class in jnlp");
                return 3;
            }
            Note("main-class: " + mainNode.Value);

            var argList = new List<string>();
            foreach (XmlNode n in doc.SelectNodes("//application-desc/argument"))
            {
                argList.Add(n.InnerText);
            }

            var argsFile = Path.Combine(bundleDir, "sessions", "args-stage2.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(argsFile));
            File.WriteAllText(argsFile, string.Join("\n\0\n", argList.ToArray()), new UTF8Encoding(false));

            var jars = new List<string> { Path.Combine(dataDir, "tools") };
            foreach (var pattern in new[] { "iKVM__*.jar", "libwin_x86_64__*.jar" })
            {
                var found = Directory.GetFiles(dataDir, pattern);
                if (found.Length > 0) jars.Add(found[0]);
            }

            string java = null;
            foreach (var candidate in new[]
            {
                Path.Combine(bundleDir, @"jre8\bin\java.exe"),
                Path.Combine(dataDir, @"jre8\bin\java.exe"),
                @"C:\Program Files\SUPERMICRO\IPMIView\jre8\bin\java.exe"
            })
            {
                if (File.Exists(candidate)) { java = candidate; break; }
            }
            if (java == null)
            {
                Note("java 8 not found");
                return 4;
            }

            var sessions = Path.Combine(bundleDir, "sessions");
            var tmp = Path.Combine(sessions, "tmp2");
            var uhome = Path.Combine(sessions, "uhome2");
            Directory.CreateDirectory(tmp);
            Directory.CreateDirectory(uhome);

            var psi = new ProcessStartInfo(java)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = bundleDir,
                Arguments = "-Duser.home=\"" + uhome + "\" " +
                            "-Djava.io.tmpdir=\"" + tmp + "\" " +
                            "-Djava.library.path=\"" + Path.Combine(dataDir, "native") + "\" " +
                            "-cp \"" + string.Join(";", jars.ToArray()) + "\" " +
                            "LaunchKVM \"" + argsFile + "\""
            };
            Note("starting: " + psi.Arguments);
            Process.Start(psi);
            Note("started ok");
            return 0;
        }
        catch (Exception e)
        {
            Note("EXCEPTION: " + e);
            return 1;
        }
    }
}
