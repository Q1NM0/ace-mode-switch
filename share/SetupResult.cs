using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using System.Threading;

namespace LocalAceSetup
{
    internal static class SetupResult
    {
        // Derive the clipboard text from the numeric result and Explain's
        // fixed messages only. The local dialog can also show a private log path.
        internal static string FailureReport(int code,string log)
        {
            string input=code==0 || (code==1603 && !String.IsNullOrEmpty(log)) ? log : "Error "+code;
            return "ACE 模式切换 4.29　安装诊断"+(code==0 ? "" : "　返回代码 "+code)+"\r\n"+Explain(input);
        }

        internal static void ShowFailure(string localMessage,string report)
        {
            try
            {
                using(var dialog=new Form { Text="ACE 模式切换 · 安装诊断", StartPosition=FormStartPosition.CenterScreen,
                    Width=495, Height=320, MinimizeBox=false, MaximizeBox=false, ShowIcon=false,
                    Padding=new Padding(18), AutoScaleMode=AutoScaleMode.Dpi })
                {
                    var body=new TextBox { Text=localMessage, ReadOnly=true, Multiline=true, WordWrap=true,
                        BorderStyle=BorderStyle.None, ScrollBars=ScrollBars.Vertical, Dock=DockStyle.Fill,
                        BackColor=dialog.BackColor, TabStop=false };
                    var bar=new FlowLayoutPanel { Dock=DockStyle.Bottom, Height=44, FlowDirection=FlowDirection.RightToLeft };
                    var close=new Button { Text="关闭",DialogResult=DialogResult.OK,Width=90,Height=33 };
                    var copy=new Button { Text="复制脱敏报告",Width=156,Height=33 };
                    copy.Click+=delegate {
                        bool ok=false;
                        // MSI custom actions can run in a multithreaded apartment.
                        ThreadStart write=delegate {
                            try { Clipboard.SetDataObject(report,true,3,80); ok=true; } catch(Exception) {}
                        };
                        try
                        {
                            if(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA) write();
                            else
                            {
                                var worker=new Thread(write);
                                worker.SetApartmentState(ApartmentState.STA);
                                worker.Start();
                                worker.Join();
                            }
                        }
                        catch(Exception) {}
                        copy.Text=ok ? "已复制脱敏报告" : "复制失败，请重试";
                    };
                    bar.Controls.Add(close); bar.Controls.Add(copy);
                    dialog.Controls.Add(body); dialog.Controls.Add(bar);
                    dialog.CancelButton=close; dialog.AcceptButton=close;
                    dialog.Shown+=delegate { close.Focus(); body.Select(0,0); };
                    dialog.ShowDialog();
                }
            }
            catch(Exception) { MessageBox.Show(localMessage,"ACE 模式切换 · 安装诊断",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        }

        internal static bool Matches(Stream input, string expected)
        {
            using (var hash = SHA256.Create())
                return String.Equals(BitConverter.ToString(hash.ComputeHash(input)).Replace("-",""),
                    expected,StringComparison.OrdinalIgnoreCase);
        }

        // A user-supplied /L path can be anywhere. Accept only MSI's default
        // TEMP log or the launcher's strict, one-level layout under TEMP.
        internal static string ReadLog(string path)
        {
            return ReadLocalLog(path,null);
        }

        // Only the launcher supplies its known per-run folder. Do not infer any
        // trusted directory from the log file name or from the MSI command line.
        internal static string ReadLog(string path, string expectedFolder)
        {
            if (String.IsNullOrWhiteSpace(expectedFolder)) return "";
            return ReadLocalLog(path,expectedFolder);
        }

        private static string ReadLocalLog(string path, string expectedFolder)
        {
            try
            {
                const StringComparison compare = StringComparison.OrdinalIgnoreCase;
                const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
                if (String.IsNullOrEmpty(path) || !Regex.IsMatch(path,@"\A[A-Za-z]:\\[^:]+\z") ||
                    !String.Equals(path,Path.GetFullPath(path),compare)) return "";
                string directory = Path.GetDirectoryName(path);
                bool privateLog = expectedFolder != null;
                if (privateLog)
                {
                    if (!String.Equals(directory,expectedFolder.TrimEnd('\\'),compare)) return "";
                }
                else
                {
                    string temp = Path.GetTempPath().TrimEnd('\\');
                    privateLog = !String.Equals(directory.TrimEnd('\\'),temp,compare);
                    if (privateLog && !String.Equals((Path.GetDirectoryName(directory) ?? "").TrimEnd('\\'),temp,compare)) return "";
                }
                if (privateLog && !Regex.IsMatch(Path.GetFileName(directory),@"\AACE-Setup-[0-9a-f]{32}\z",options)) return "";
                string filePattern = privateLog ? @"\AMSI[0-9a-f]{32}\.log\z" : @"\AMSI[0-9A-Za-z]+\.log\z";
                if (!Regex.IsMatch(Path.GetFileName(path),filePattern,options)) return "";
                if (new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed) return "";
                for (DirectoryInfo d = new DirectoryInfo(directory); d != null; d = d.Parent)
                    if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return "";
                if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return "";
                using (var stream = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > 4*1024*1024) return "";
                    using (var text = new StreamReader(stream,Encoding.Default,true))
                    {
                        char[] buffer = new char[(int)stream.Length];
                        return new string(buffer,0,text.ReadBlock(buffer,0,buffer.Length));
                    }
                }
            }
            catch (Exception) { return ""; }
        }

        internal static string Explain(string log)
        {
            if (log == null) log = "";
            if (log.Contains("仅供只读打包检查，测试包无法安装。")) return "此测试包禁止安装，请使用正式安装包。";
            if (log.Contains("需要 Microsoft .NET Framework 4.8")) return "需要 Microsoft .NET Framework 4.8 或更高版本，请先检查 Windows 更新。";
            if (log.Contains("请在 64 位 Windows 10 或 Windows 11 上安装")) return "此安装包适用于 64 位 Windows 10 或 11。";
            if (log.Contains("电脑上已安装相同或更高版本")) return "已安装相同或更高版本。请在开始菜单搜索「ACE 模式切换」。";
            if (log.Contains("ACE_LOCATION_FAILED SPACE ")) return "安装预检发现没有可用空间。请检查系统盘、临时目录和所选磁盘，释放空间后重试。";
            if (log.Contains("ACE_LOCATION_FAILED TEMP ")) return "临时目录不可用。请检查 TEMP 和 TMP 位置与写入权限，或运行完整 EXE 使用备用目录。";
            if (log.Contains("ACE_LOCATION_FAILED OLD ")) return "旧版程序文件和安装登记不匹配。请核对 Windows 已安装的应用，或选择空的程序目录并保留原数据。";
            if (log.Contains("ACE_LOCATION_FAILED ACCESS ")) return "安装目录或登记的访问权限不足。请核对 Windows 授权，或尝试其他空目录。";
            if (log.Contains("ACE_LOCATION_FAILED"))
                return "无法使用所选目录。请确认两个位置分开、磁盘可用且目录可写。也可以选择两个新的空目录。";
            if (log.Contains("ACE_PICKER_FAILED"))
                return "无法打开位置选择窗口。请确认系统已安装 .NET Framework 4.8 或更高版本。";
            // WiX reports its extraction failure before the generic MSI exit.
            // A Cabinet error number is not a Win32 code, even when both equal 5.
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            Match temp = Regex.Match(log,
                @"(?:Failed to (?:create|extract to|get user) (?:a )?temp(?:orary)? (?:directory|folder)|无法(?:创建|写入|访问|获取)临时(?:目录|文件夹)|临时(?:目录|文件夹)(?:已满|无法访问|不可用)|The Temp folder is either full or inaccessible)[^\r\n]{0,256}",
                options);
            if (temp.Success)
            {
                bool cabinet = Regex.IsMatch(temp.Value,@"Cabinet error|extract to",options);
                Match system = Regex.Match(temp.Value,@"(?:\bError(?: +code)?|错误(?:代码|码)?(?:是|为)?)\s*(?:[:：]\s*)?(0x[0-9a-f]{1,8}|[0-9]{1,5})(?![0-9a-z])",options);
                string n = system.Groups[1].Value;
                string label = n.Length == 0 ? "" : (cabinet ? "解压代码 " : "错误代码 ") + n + "。";
                if (cabinet) return "安装组件解压到临时目录时失败。" + label + "请检查系统盘剩余空间，并重新下载完整的安装包。";
                bool denied = n == "5" || Regex.IsMatch(temp.Value,@"\b0x(?:80070005|0*5)\b|Access (?:is )?denied|拒绝访问",options);
                return "安装程序无法使用临时目录。" + label + (denied ? "访问被拒绝，请检查临时目录的写入权限。" :
                    "请检查临时目录是否存在、可写且空间充足。") + "请从本机运行完整 EXE 并确认 Windows 授权。若仍失败，请记下错误提示。";
            }

            string code = "";
            foreach (Match m in Regex.Matches(log,@"(?:\bError(?: +code| +status)?|错误(?:代码|状态|码)?(?:是|为)?|MainEngineThread is returning)\s*(?:[:：]\s*)?(5|[0-9]{3,4})(?![0-9a-z])",options))
            {
                string n = m.Groups[1].Value;
                // Preserve an actionable MSI diagnostic over its nested Win32
                // code or a more general custom action / engine return code.
                if (code == "" || code == "1603" || (n != "1603" && n != "1722" && n != "1723" && n != "5")
                    || (n == "5" && (code == "1722" || code == "1723"))) code = n;
            }
            if (code == "" || code == "1603" || code == "1722" || code == "1723")
            {
                if (Regex.IsMatch(log,@"\b0x80070005\b",options)) code = "0x80070005";
                else if (Regex.IsMatch(log,@"Access (?:is )?denied|拒绝访问",options))
                    return "访问被拒绝。请记下错误提示，检查安装位置和临时目录的读写权限，并核对 Windows 管理员授权。";
            }
            string hint;
            switch (code)
            {
                case "112": case "1307": hint = "磁盘空间不足。请检查系统盘和目标盘的剩余空间。"; break;
                case "5": case "0x80070005": hint = "访问被拒绝。请检查安装位置和临时目录的读写权限，并核对 Windows 管理员授权。"; break;
                case "1303": case "1304": case "1310": case "1321": case "1402": case "1406": case "1925":
                    hint = "请检查目标位置的读写权限和 Windows 的管理员授权。"; break;
                case "1602": hint = "安装已取消。准备好后重新打开安装包。"; break;
                case "1618": hint = "另一项安装正在运行。请等它结束后再试。"; break;
                case "1619": case "1620": case "1335": case "1308":
                    hint = "无法读取安装文件。请完整解压离线包，或重新下载后再试。"; break;
                case "1625": hint = "系统策略限制了安装。请联系电脑管理员。"; break;
                case "1632": hint = "临时目录空间不足或无法访问。请检查临时目录是否存在、可写且有足够空间。"; break;
                case "1633": hint = "安装包与当前系统不兼容。请使用 64 位 Windows 10 或 11。"; break;
                case "1638": hint = "已安装其他版本。请在已安装的应用中查看版本。"; break;
                case "1714": hint = "Windows 无法移除旧版。请保留原数据并检查旧版的安装记录。"; break;
                case "1722": hint = "安装所需的程序未能正常完成。请从本机运行完整 EXE，并记下安装失败时所在步骤。"; break;
                case "1723": hint = "Windows 无法运行安装所需的 DLL。请核对完整安装包和 .NET Framework 4.8，并记录错误码。"; break;
                case "2203": hint = "Windows 无法打开安装数据库。请检查安装包能否读取、临时目录能否写入，并记下系统错误码。"; break;
                case "": return "暂时无法确定原因。请记录刚才的提示或查看 Windows 事件查看器中 MsiInstaller 的应用程序记录。";
                default: hint = "这个代码无法单独说明原因。请查看安装日志中更早的错误记录。"; break;
            }
            return "安装错误 " + code + "\r\n\r\n" + hint;
        }
    }
}
