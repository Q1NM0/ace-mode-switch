using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Microsoft.Win32;

namespace LocalAceSwitch
{
    internal static class Engine
    {
        private const RegistryHive Machine = RegistryHive.LocalMachine;
        private const RegistryView Native = RegistryView.Registry64;
        private const string Services = @"SYSTEM\CurrentControlSet\Services\";
        private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
        private const string Backup = @"SOFTWARE\LocalAceSwitch";
        private const string Options = @"Software\LocalAceSwitch\Preferences";
        private const string Minimal = "MinimalStartup", RestartMarker = "RestartPending";
        private const string MutexName = @"Global\LocalAceSwitch.Settings.204C77DD";
        private static readonly string Files = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        internal static string Name(Mode mode)
        {
            switch (mode)
            {
                case Mode.Daily: return "日常模式";
                case Mode.Ace: return "ACE 模式";
                default: throw new ArgumentOutOfRangeException("mode");
            }
        }

        private static void Service(Plan plan, string name, string path, int type, int wanted, bool required)
        {
            string key = Services + name;
            object current = plan.Value(Machine, Native, key, "Start");
            if (current == null)
            {
                plan.Check(!required, "未安装 " + name + "，请先通过对应客户端修复反作弊组件。");
                return;
            }
            string image = plan.Value(Machine, Native, key, "ImagePath") as string;
            image = Environment.ExpandEnvironmentVariables((image ?? "").Trim().Trim('"'));
            if (image.StartsWith(@"\??\", StringComparison.Ordinal)) image = image.Substring(4);
            bool matches = String.Equals(image, path, StringComparison.OrdinalIgnoreCase)
                && Object.Equals(plan.Value(Machine, Native, key, "Type"), type);
            plan.Check(matches, name + " 的安装路径或服务类型已改变，请检查对应客户端的安装。");
            bool valid = current is int && (int)current >= 1 && (int)current <= 4;
            plan.Check(valid, name + " 使用了无法识别的启动类型。");
            if (required) plan.Check(File.Exists(path), "未找到 " + path);
            if (valid && matches) plan.Service(name, wanted);
        }

        private static bool MatchesTray(object command, string path)
        {
            string value = command as string;
            return String.Equals(value, path, StringComparison.OrdinalIgnoreCase)
                || String.Equals(value, "\"" + path + "\"", StringComparison.OrdinalIgnoreCase);
        }

        private static void AceTray(Plan plan, bool enable)
        {
            string path = Path.Combine(Files, "AntiCheatExpert", "ACE-Tray.exe");
            object current = plan.Value(Machine, Native, Run, "ACE-Tray");
            if (current != null && !MatchesTray(current, path))
            {
                plan.Check(false, "ACE 托盘启动项指向了其他程序，请先核对安装。");
                return;
            }
            if (enable)
            {
                object saved = plan.Value(Machine, Native, Backup, "TrayCommand");
                plan.Check(File.Exists(path), "未找到 " + path);
                // Preserve the original command quoting from v1 when available.
                plan.Set(Machine, Native, Run, "ACE-Tray", current ?? (MatchesTray(saved, path) ? saved : "\"" + path + "\""));
            }
            else
            {
                if (current != null) plan.Set(Machine, Native, Backup, "TrayCommand", current);
                plan.Set(Machine, Native, Run, "ACE-Tray", null);
            }
        }

        internal static Plan Build(SystemStore store, Mode mode, bool openClient = false)
        {
            if (!Enum.IsDefined(typeof(Mode), mode)) throw new ArgumentOutOfRangeException("mode");
            var plan = new Plan(store);
            bool ace = mode == Mode.Ace;
            if (openClient && ace)
                plan.Check(File.Exists(LauncherPlan.LoginHelper), "登录检查程序缺失，请恢复模式切换工具安装目录中的 ModeLogin.exe。");
            string bootFile = Path.Combine(Files, "AntiCheatExpert", "ACE-BOOT.sys");
            Service(plan, "ACE-BOOT", bootFile, 1, ace ? 1 : 4, true);
            plan.Check(PausePlan.Verified(store,bootFile),"预启动驱动的身份或路径无法核验，请先通过官方客户端修复。");

            AceTray(plan, ace);

            LauncherPlan.Build(plan, mode, openClient);
            PausePlan.Append(store,plan,mode);
            // A pre-4.26 profile is already saved. Its game choices migrate
            // separately on first normal open, not as a new mode switch.
            if(plan.Edits.Count!=0) GameStartup.Transfer(store,plan,!ace);
            return plan;
        }

        internal static string Preview(Mode mode)
        {
            Plan plan = InspectMode(mode);
            if (plan.Issues.Count > 0)
                throw new InvalidOperationException("无法应用" + Name(mode) + "。\r\n" + String.Join("\r\n", plan.Issues));
            string result = plan.Edits.Count == 0 ? "已符合所选启动配置。" :
                String.Join("\r\n", plan.Edits.Select(e => "• " + e.Summary()));
            return result;
        }

        private static string Running(string name)
        {
            try
            {
                using (var service = new ServiceController(name))
                {
                    switch (service.Status)
                    {
                        case ServiceControllerStatus.Running: return "运行中";
                        case ServiceControllerStatus.Stopped: return "已停止";
                        default: return "正在切换";
                    }
                }
            }
            catch (InvalidOperationException) { return "不可用"; }
        }

        private static string Probe(Func<string> read)
        {
            try { return read(); }
            catch (Exception) { return "未知"; }
        }

        internal static bool PermissionFailure(Exception error)
        {
            return ComponentReport.AccessDenied(error);
        }

        private static Plan InspectMode(Mode mode)
        {
            var store = new SystemStore();
            try
            {
                var plan = Build(store, mode);
                if (plan.OpenClient && plan.ClientPath != null)
                {
                    plan.ClientTrusted = ClientInfo.VerifyPublisher(plan.ClientPath);
                    plan.Check(plan.ClientTrusted == true, "国服启动器的厂商签名校验失败，请用官方客户端修复。");
                }
                return plan;
            }
            catch (Exception e)
            {
                var failed = new Plan(store);
                failed.Check(false, "未能检查" + Name(mode) + "。" +
                    (PermissionFailure(e) ? "权限不足，无法读取配置。" : e.Message));
                return failed;
            }
        }


        private const RegistryHive User = RegistryHive.CurrentUser;
        private static bool FileAvailable(Snapshot state, string path)
        {
            try { return (File.GetAttributes(path) & FileAttributes.Directory) == 0; }
            catch (FileNotFoundException) { return false; }
            catch (DirectoryNotFoundException) { return false; }
            catch (Exception e)
            {
                state.UnreadableFiles.Add(Path.GetFileName(path));
                if (PermissionFailure(e)) state.AccessDenied = true;
                return false;
            }
        }
        internal static Snapshot Inspect()
        {
            var state = new Snapshot();
            var store = new SystemStore();
            state.Daily = InspectMode(Mode.Daily);
            state.Ace = InspectMode(Mode.Ace);
            state.Driver = Probe(() => Running("ACE-BOOT"));
            state.Tray = Probe(() => ClientInfo.InSession("ACE-Tray") ? "运行中" : "未运行");
            state.Integrity = Probe(IntegrityPlan.Runtime);
            state.DriverFile = FileAvailable(state,Path.Combine(Files,"AntiCheatExpert","ACE-BOOT.sys"));
            state.TrayFile = FileAvailable(state,Path.Combine(Files,"AntiCheatExpert","ACE-Tray.exe"));
            state.Helper = FileAvailable(state,LauncherPlan.LoginHelper);
            state.HasBackup = Baseline.Exists(store);
            try { state.LastApplied=Baseline.LastApplied(store); }
            catch(Exception) { state.LastApplied=null; } // A damaged undo must not hide live status.
            state.HasPause = store.Read(PausePlan.Record).Data != null;
            state.Components = ComponentReport.Inspect();
            PausePlan.DescribeCoverage(state.Daily,state.Components);
            PausePlan.DescribeCoverage(state.Ace,state.Components);
            if (state.Daily.ComponentNote.Length > 0)
                state.Components.Detail += "\n" + state.Daily.ComponentNote;
            state.LegacyDaily = !state.HasPause &&
                Object.Equals(state.Daily.Value(Machine,Native,Services+"ACE-BOOT","Start"),3) &&
                state.Daily.Value(Machine,Native,Run,"ACE-Tray") == null;
            if (state.Daily.Edits.Count != 0) CheckIdle(state.Daily,state.Components);
            if (state.Ace.Edits.Count != 0) CheckGame(state.Ace,state.Components);
            state.Boot = StartupAudit.BootTime();
            try { state.Duplicates = DuplicateCheck.Inspect(); }
            catch (Exception) { state.Duplicates = new DuplicateReport { Summary = "部分位置无法确认", Detail = "无法核对所有安装目录，请稍后重试。", Warning = true }; }
            object entry = state.Daily.Value(User,Native,StartupAudit.Run,StartupAudit.Name);
            state.Audit = StartupAudit.Parse(entry as string);
            state.MinimalStartup=IsMinimal(state.Daily);
            state.LocalRestart=LocalRestart(state.Daily);
            foreach (var mode in new[] { Mode.Daily, Mode.Ace })
            {
                var plan = state.For(mode);
                if (plan.Edits.Count == 0) continue;
                plan.Check(entry == null || state.Audit != null,"登录检查项名称已被其他程序使用。");
                plan.Check(state.Helper,"缺少登录检查助手，请重新安装本工具。");
                plan.Restart = NeedsRestart(mode,plan, state.Driver,state.Audit ?? state.LocalRestart,state.Boot);
                Baseline.CheckConflicts(store,plan);
            }
            state.Checked = DateTime.Now;
            return state;
        }
        internal static bool NeedsRestart(Mode mode, Plan plan, string driver, StartupAudit previous, long boot)
        {
            if (previous != null && previous.Ace == (mode == Mode.Ace) && previous.Pending(boot))
                return true;
            bool changingDriver = plan.Edits.Any(e => e.Slot.Service == "ACE-BOOT");
            if (mode == Mode.Ace) return changingDriver || driver != "运行中";
            return changingDriver && driver != "已停止";
        }

        internal static string Describe() { return Inspect().Report(); }
        internal static void Apply(Mode mode, Plan preview,Action saveOption=null,GameChoices games=null)
        {
            if (preview == null || preview.Issues.Count != 0 || preview.Edits.Count == 0)
                throw new InvalidOperationException("没有可以应用的变更。");
            try
            {
                WithLock(() => Commit(new SystemStore(),mode,preview,true,saveOption,games));
                Activity.Log("切换成功", Name(mode) + "，" + preview.Edits.Count + " 项配置");
            }
            catch (Exception failure)
            {
                Activity.Log("切换失败",Name(mode) + " · " + FailureReason(failure));
                throw;
            }
        }
        internal static string FailureReason(Exception e)
        {
            if (e is UnauthorizedAccessException || e is System.Security.SecurityException) return "权限不足";
            if (e.Message.Contains("备份")) return "备份冲突或验证失败";
            if (e.Message.Contains("签名")) return "签名验证未通过";
            if (e.Message.Contains("回读")) return "回读不一致";
            if (e.Message.Contains("变化") || e.Message.Contains("修改")) return "配置已变化";
            if (e.Message.Contains("未能还原")) return "有项目未能还原";
            if (e.Message.Contains("另一个窗口")) return "另一个窗口正在操作";
            return "未通过检查，请刷新";
        }

        internal static bool IsMinimal(Plan plan)
        {
            return Object.Equals(plan.Value(User,Native,Options,Minimal),1);
        }
        // With no Verify command in Run, only remember the mode and boot.
        // This account-local value is data, never a command to be executed.
        internal static StartupAudit LocalRestart(Plan plan)
        {
            string value=plan.Value(User,Native,Options,RestartMarker) as string;
            long boot;
            if(String.IsNullOrEmpty(value) || value.Length<2 || value.Length>18 ||
                (value[0]!='A' && value[0]!='D') ||
                !Int64.TryParse(value.Substring(1),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out boot) ||
                boot<=0 || boot>DateTime.MaxValue.Ticks/TimeSpan.TicksPerSecond) return null;
            return new StartupAudit { Ace=value[0]=='A', Restart=true, Boot=boot };
        }
        private static void RememberRestart(Plan plan,bool ace,bool restart,long boot)
        {
            plan.Set(User,Native,Options,RestartMarker,
                restart ? (ace ? "A" : "D")+boot.ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
        }
        internal static Plan MinimalChanges(SystemStore store,bool enabled)
        {
            var plan=new Plan(store);
            if(enabled && GameStartup.Daily(plan))
            {
                GameStartup.Transfer(store,plan,true);
                Baseline.CheckConflicts(store,plan);
            }
            var option=plan.Value(User,Native,Options,Minimal);
            plan.Check(option==null || Object.Equals(option,1),"极简启动设置无法识别，请先核对账户配置。");
            plan.Set(User,Native,Options,Minimal,enabled ? (object)1 : null);
            if(enabled)
            {
                var entry=plan.Value(User,Native,StartupAudit.Run,StartupAudit.Name);
                var audit=StartupAudit.Parse(entry as string);
                plan.Check(entry==null || audit!=null,"登录检查项名称已被其他程序使用。");
                if(audit!=null)
                {
                    RememberRestart(plan,audit.Ace,audit.Restart,audit.Boot);
                    plan.Set(User,Native,StartupAudit.Run,StartupAudit.Name,null);
                }
            }
            return plan;
        }
        internal static void SetMinimalStartup(bool enabled)
        {
            WithLock(delegate {
                var store=new SystemStore();
                var plan=MinimalChanges(store,enabled);
                ApplyReadBack(store,plan);
            });
            Activity.Log("极简启动",enabled ? "已开启。切换后手动打开工具核对。" : "已关闭。下次切换后随登录核对。");
        }
        internal static void RemoveAudit(Plan plan)
        {
            var entry = plan.Value(User,Native,StartupAudit.Run,StartupAudit.Name);
            if (StartupAudit.Parse(entry as string) != null)
                plan.Set(User,Native,StartupAudit.Run,StartupAudit.Name,null);
            if(LocalRestart(plan)!=null) RememberRestart(plan,false,false,0);
        }
        internal static void RemoveStartupOptions(Plan plan)
        {
            RemoveAudit(plan);
            if(IsMinimal(plan)) plan.Set(User,Native,Options,Minimal,null);
        }
        internal static Plan Recovery(SystemStore store, bool discard)
        {
            var plan = discard ? Baseline.Discard(store) : Baseline.Restore(store);
            if (!discard && plan.Issues.Count == 0) PausePlan.Append(store,plan,Mode.Ace);
            if (!discard && plan.Issues.Count == 0)
            {
                var boot=plan.Edits.FirstOrDefault(e=>e.Slot.Service=="ACE-BOOT");
                if(boot!=null && (Object.Equals(boot.After.Data,1) || Object.Equals(boot.After.Data,4)))
                    GameStartup.Transfer(store,plan,Object.Equals(boot.After.Data,4),true);
                RemoveAudit(plan);
            }
            return plan;
        }
        internal static void Restore(Plan preview, bool discard = false)
        {
            try
            {
                WithLock(delegate {
                    var store = new SystemStore();
                    var now = Recovery(store,discard);
                    if (!now.Matches(preview) || now.Issues.Count != 0 || now.Edits.Count == 0)
                        throw new InvalidOperationException("恢复预览已变化，未写入设置。请刷新后重试。");
                    var last=store.Read(Baseline.LastSwitch);
                    if(last.Data!=null)
                        now.Edits.Add(new Edit { Slot=Baseline.LastSwitch, Before=last, After=Setting.From(null) });
                    ApplyReadBack(store,now);
                });
                Activity.Log("配置备份", discard ? "已放弃旧备份，未更改配置" : "已恢复原设置");
            }
            catch (Exception e) { Activity.Log("恢复失败",FailureReason(e)); throw; }
        }
        internal static void ApplyReadBack(SystemStore store,Plan plan)
        {
            plan.Apply(delegate {
                foreach (var edit in plan.Edits)
                    if (!store.Read(edit.Slot).Same(edit.After))
                        throw new InvalidOperationException(edit.Slot.Label + " 回读不一致。");
            });
        }
        internal static void WithLock(Action work)
        {
            using (var user = WindowsIdentity.GetCurrent())
                if (!new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("请以管理员身份打开模式切换工具。");
            var acl = new MutexSecurity();
            foreach (var group in new[] { WellKnownSidType.BuiltinAdministratorsSid, WellKnownSidType.LocalSystemSid })
                acl.AddAccessRule(new MutexAccessRule(new SecurityIdentifier(group, null), MutexRights.FullControl, AccessControlType.Allow));
            bool created;
            using (var mutex = new Mutex(false, MutexName, out created, acl))
            {
                bool held = false;
                try
                {
                    try { held = mutex.WaitOne(TimeSpan.FromSeconds(8)); }
                    catch (AbandonedMutexException) { held = true; }
                    if (!held) throw new InvalidOperationException("另一个窗口正在切换模式，请稍后再试。");
                    work();
                }
                finally { if (held) mutex.ReleaseMutex(); }
            }
        }


        internal const string Occupied = "仍有占用。可用「协助退出」请求正常关闭游戏和启动器，或等待组件自行释放。";
        internal const string UnknownUse = "暂时无法确认占用状态。请查看「故障诊断」并刷新，原设置已保留。";
        internal const string DeniedStatus = "Windows 拒绝读取部分组件状态。请确认管理员授权后刷新，原设置已保留。";
        internal static void CheckGame(Plan plan,ComponentReport report)
        {
            // Restoring startup settings does not require stopping ACE services or the tray.
            plan.Check(!report.GameUncertain && !report.GameActive,report.GameUncertain ? UnknownUse : Occupied);
        }
        internal static void CheckIdle(Plan plan,ComponentReport report)
        {
            // A registration must also be one the plan has already excluded
            // from edits as a confirmed missing file, with no saved value.
            plan.Check(report.ResidueMatches(plan.ResidualMissing),
                "登记与文件检查结果不一致。请刷新状态，核对「故障诊断」。");
            plan.Check(report.CanPause, report.ServiceAccessDenied ? DeniedStatus : report.Unknown ? UnknownUse : Occupied);
        }
        internal static Plan UndoPreview(SystemStore store)
        {
            var plan=Baseline.SwitchPreview(store);
            if(plan.Issues.Count!=0 || !plan.UndoMode.HasValue || plan.Edits.Count==0) return plan;
            var entry=plan.Value(User,Native,StartupAudit.Run,StartupAudit.Name);
            plan.Check(entry==null || StartupAudit.Parse(entry as string)!=null,"登录核对项已变化，请先核对启动设置。");
            plan.Check(File.Exists(LauncherPlan.LoginHelper),"缺少登录助手，请先修复安装。");
            var observation=store.ObserveComponents();
            if(plan.UndoMode==Mode.Daily)
            {
                PausePlan.DescribeCoverage(plan,observation);
                CheckIdle(plan,observation);
            }
            else CheckGame(plan,observation);
            return plan;
        }
        internal static void CommitUndo(SystemStore store,Plan preview)
        {
            var plan=UndoPreview(store);
            if(plan.Issues.Count!=0 || !plan.UndoMode.HasValue || plan.Edits.Count==0 || !plan.Matches(preview))
                throw new InvalidOperationException("撤销预览已变化，未写入设置。请重新核对。");
            Mode target=plan.UndoMode.Value;
            var transaction=Baseline.WithBackup(store,plan);
            AddAudit(plan,transaction,target);
            transaction.Edits.Add(new Edit { Slot=Baseline.LastSwitch, Before=plan.UndoToken, After=Setting.From(null) });
            transaction.Apply(delegate {
                var check=Build(store,target);
                if(check.Issues.Count!=0 || check.Edits.Count!=0 ||
                    transaction.Edits.Any(e=>!store.Read(e.Slot).Same(e.After)))
                    throw new InvalidOperationException("撤销后回读与切换前配置不一致。");
            });
        }
        internal static void UndoSwitch(Plan preview)
        {
            try
            {
                WithLock(()=>CommitUndo(new SystemStore(),preview));
                Activity.Log("撤销切换","已恢复切换前的启动设置。");
            }
            catch(Exception e) { Activity.Log("撤销失败",FailureReason(e)); throw; }
        }
        // Never replay the previous boot's command. Recompute pending restart
        // and login status against this boot and the current minimal preference.
        private static void AddAudit(Plan plan,Plan changes,Mode mode)
        {
            var entry=plan.Value(User,Native,StartupAudit.Run,StartupAudit.Name);
            var previous=StartupAudit.Parse(entry as string);
            if(entry!=null && previous==null)
                throw new InvalidOperationException("登录检查项名称已被占用，未写入。");
            long boot=StartupAudit.BootTime();
            bool restart=NeedsRestart(mode,plan,Running("ACE-BOOT"),previous ?? LocalRestart(plan),boot);
            bool minimal=IsMinimal(plan);
            RememberRestart(changes,mode==Mode.Ace,minimal && restart,boot);
            changes.Set(User,Native,StartupAudit.Run,StartupAudit.Name,
                minimal ? null : StartupAudit.Create(mode==Mode.Ace,restart,boot));
        }
        internal static void Commit(SystemStore store, Mode mode, Plan preview, bool protect = false,Action saveOption=null,GameChoices games=null)
        {
            if (preview.OpenClient && !ClientInfo.VerifyPublisher(preview.ClientPath))
                throw new InvalidOperationException("无法验证启动器签名，未修改配置。");
            // Complete potentially slow installation and signature checks first,
            // then recheck mode settings and game occupancy just before writing.
            var refreshed=mode==Mode.Ace && games!=null && games.Changed ? GameStartup.SwitchOptions(store) : null;
            bool knownOrigin=false;
            if(protect)
            {
                try
                {
                    var prior=Build(store,mode==Mode.Ace ? Mode.Daily : Mode.Ace);
                    knownOrigin=prior.Issues.Count==0 && prior.Edits.Count==0;
                }
                catch(Exception) { knownOrigin=false; }
            }
            Plan plan = Build(store, mode, preview.OpenClient);
            if (plan.Edits.Count > 0)
            {
                var observation = store.ObserveComponents();
                if (mode == Mode.Daily)
                {
                    PausePlan.DescribeCoverage(plan,observation);
                    CheckIdle(plan,observation);
                }
                else CheckGame(plan,observation);
                if (plan.Issues.Count != 0) throw new InvalidOperationException(String.Join("\n",plan.Issues));
            }
            if (!preview.Matches(plan))
                throw new InvalidOperationException("预览后配置已发生变化，本次未写入。请重新核对变更。");
            if(refreshed!=null) games.Merge(plan,refreshed);
            var changes = protect ? Baseline.WithBackup(store,plan) : plan;
            if (protect && plan.Edits.Count > 0 && changes.Issues.Count == 0)
            {
                Baseline.SaveSwitch(store,mode,plan,changes,knownOrigin);
                AddAudit(plan,changes,mode);
            }
            changes.Apply(delegate {
                Plan actual = Build(store, mode, preview.OpenClient);
                if (actual.Edits.Count + actual.Issues.Count != 0 ||
                    !String.Equals(plan.ClientPath, actual.ClientPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("配置回读与所选模式不一致。");
                // The optional preference is an atomic write. Keep it last:
                // a failed save must roll back the mode changes too.
                if(mode==Mode.Ace && saveOption!=null) saveOption();
            });
        }
    }

    internal sealed class Snapshot
    {
        internal Plan Daily, Ace;
        internal Mode? LastApplied;
        internal string Driver, Tray, Integrity;
        internal DateTime Checked;
        internal StartupAudit Audit, LocalRestart;
        internal bool MinimalStartup;
        internal DuplicateReport Duplicates;
        internal ComponentReport Components;
        internal bool HasPause, LegacyDaily;
        internal long Boot;
        internal bool HasBackup, DriverFile, TrayFile, Helper;
        internal bool AccessDenied;
        internal readonly System.Collections.Generic.List<string> UnreadableFiles = new System.Collections.Generic.List<string>();
        internal Plan For(Mode mode) { return mode == Mode.Daily ? Daily : Ace; }
        internal Mode? Saved
        {
            get
            {
                if (Daily.Issues.Count == 0 && Daily.Edits.Count == 0) return Mode.Daily;
                if (Ace.Issues.Count == 0 && Ace.Edits.Count == 0) return Mode.Ace;
                return null;
            }
        }
        internal string SavedName { get { return Saved.HasValue ? Engine.Name(Saved.Value) : LegacyDaily ? "旧版日常模式" : "自定义配置"; } }
        internal bool Waiting
        {
            get
            {
                var check=Audit ?? LocalRestart;
                return Saved.HasValue && check!=null && check.Ace==(Saved==Mode.Ace) && check.Pending(Boot);
            }
        }
        internal bool ActivityWarning
        {
            get { return Components == null || Components.Unknown || (Components.Busy && Saved != Mode.Ace); }
        }
        internal bool Attention
        {
            get
            {
                if (!Saved.HasValue || !Helper) return true;
                if (Waiting) return false;
                if (ActivityWarning || Daily.CoverageWarning) return true;
                if (Saved == Mode.Daily && (Driver != "已停止" || Tray != "未运行")) return true;
                return (Driver != "运行中" && Driver != "已停止") ||
                    (Saved == Mode.Ace && (Driver != "运行中" || (Tray != "运行中" && Audit == null)));
            }
        }
        internal string Status
        {
            get
            {
                if (Waiting) return SavedName + "已保存，等待重启";
                if (Attention) return SavedName + "，需要核对";
                if (Audit != null) return SavedName + "已保存，等待登录核对";
                return Saved == Mode.Daily ? "日常模式，已识别组件未运行" : SavedName + "已生效";
            }
        }
        internal string Hint
        {
            get
            {
                if (LegacyDaily) return "保留了旧版按需启动设置。可预览并应用新版日常模式。";
                if (!Saved.HasValue) return "配置与预设不完全匹配。选择一种模式可查看差异。";
                if (!Helper) return UnreadableFiles.Contains("ModeLogin.exe") ?
                    "无法读取登录检查助手，请核对访问权限。" : "缺少登录检查助手，请修复安装。";
                if (Waiting) return MinimalStartup || Audit==null ? "请先保存手头的工作。重启后打开工具核对。" :
                    "请先保存手头的工作。重启并登录后会自动核对，结果记入历史。";
                if (Driver != "运行中" && Driver != "已停止") return "暂时无法确认驱动状态，请刷新或检查安装。";
                if (Saved == Mode.Ace && Driver != "运行中") return "ACE 驱动未运行，请检查官方客户端及启动设置。";
                if (Components == null || Components.Unknown)
                    return "暂时无法确认部分组件的状态，请刷新或查看「故障诊断」。";
                if (Saved == Mode.Daily && (Components.Busy || Driver != "已停止" || Tray != "未运行"))
                    return "启动设置已保存。无需手动退出 ACE 托盘，重启后再核对运行状态。";
                if (Daily.CoverageWarning)
                    return "部分组件仍需核对，请打开「故障诊断」查看原因。";
                if (Audit != null) return "无需为这次更改重启。下次登录时会自动核对并记录结果。";
                if (Saved == Mode.Ace && Tray != "运行中") return "托盘当前未运行，可在下次登录后复查。";
                return Daily.MissingNotice;
            }
        }
        internal string Report()
        {
            return ReportWithStatus(Status);
        }
        internal string ReportWithStatus(string status)
        {
            return "ACE 模式切换 4.31　" + Checked.ToString("yyyy-MM-dd HH:mm:ss") +
                "\r\n状态　" + status + "\r\n本次开机\r\nACE 预启动驱动　" + Driver +
                "\r\nACE 托盘　" + Tray + "\r\n内存完整性　" + Integrity +
                "\r\nACE 安装检查　" + Duplicates.Summary +
                "\r\nACE 组件　" + (Components == null ? "未核对" : Components.Summary) +
                (Daily.InactiveMissing.Length > 0 ? "\r\n文件缺失且已停止　" + Daily.InactiveMissing.Length + " 项（仅提示）" : "") +
                (Daily.ResidualMissing.Length > 0 ? "\r\n仅剩登记，文件缺失且未检测到加载　" + Daily.ResidualMissing.Length + " 项（仅提示）" : "") +
                (Daily.CoverageWarning ? "\r\n部分登记仍需核对，请查看故障诊断。" : "") +
                "\r\n日常模式检查　" + (Daily.Issues.Count == 0 ? "通过" :
                    Daily.Issues.Count == 1 && Daily.Issues[0] == Engine.Occupied ? "暂有占用" : "待核对") +
                "\r\nACE 模式检查　" + (Ace.Issues.Count == 0 ? "通过" :
                    Ace.Issues.Count == 1 && Ace.Issues[0] == Engine.Occupied ? "暂有占用" : "待核对") +
                "\r\n原设置备份　" + (HasBackup ? "已保存" : "尚无") +
                (Hint == null || Hint == Daily.MissingNotice ? "" : "\r\n" + Hint);
        }
    }
}
