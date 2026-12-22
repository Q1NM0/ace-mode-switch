using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;

namespace LocalAceSwitch
{
    // A change on the desktop source of exactly one PnP monitor.
    // Probe never calls ChangeDisplaySettingsEx, even with CDS_TEST.
    internal sealed class ScreenMode
    {
        private static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
        private static readonly object Gate=new object();
        private const uint Width=1568,Height=1080;
        internal const string DefaultSize="1568x1080";
        private const int Attempts=16;
        internal readonly string Description;
        internal string DeviceName { get; private set; }
        private readonly string monitor,link;
        private readonly Backend backend;
        private readonly Mode original,target;
        private readonly Trial trial;
        internal bool IsTrial { get { return trial!=null; } }
        internal string MonitorId { get { return monitor; } }
        internal string Link { get { return link; } }
        internal Mode OriginalMode { get { return original; } }
        internal Mode TargetMode { get { return target; } }
        private bool pending,trialOpen,persistent;

        // DEVMODEW. Preserve the driver's returned data. Only the five display
        // fields below are submitted; never move a desktop or change scaling.
        [StructLayout(LayoutKind.Explicit,Size=220)]
        internal struct Mode
        {
            [FieldOffset(68)] internal ushort Size;
            [FieldOffset(72)] internal uint Fields;
            [FieldOffset(84)] internal uint Orientation;
            [FieldOffset(168)] internal uint Bits;
            [FieldOffset(172)] internal uint X;
            [FieldOffset(176)] internal uint Y;
            [FieldOffset(180)] internal uint Flags;
            [FieldOffset(184)] internal uint Hz;
            internal string Resolution { get { return X+"x"+Y; } }
            internal string Aspect
            {
                get
                {
                    if(X>0 && Y>0)
                    {
                        if(3L*X==4L*Y) return "4:3";
                        if(9L*X==16L*Y) return "16:9";
                        if(10L*X==16L*Y) return "16:10";
                        if(4L*X==5L*Y) return "5:4";
                    }
                    return "自定义拉伸";
                }
            }
            internal string Caption { get { return ToString()+" · "+Aspect; } }

            internal bool Matches(Mode other)
            {
                return X==other.X && Y==other.Y && Bits==other.Bits && Hz==other.Hz &&
                    Flags==other.Flags && Orientation==other.Orientation;
            }
            public override string ToString() { return X+" × "+Y+" · "+Hz+" Hz"; }
        }
        internal sealed class Route
        {
            internal string Name,Path;
            internal int Left,Top;
            internal Func<Mode> Preferred;
        }
        internal sealed class Trial
        {
            internal Action Apply,Restore;
        }
        internal abstract class Backend
        {
            internal abstract string[] Links(string id);
            internal virtual string[] DesktopLinks(MonitorItem item) { return Links(item.Id); }
            internal abstract Route[] Active();
            internal abstract Mode Current(string name);
            internal abstract Mode Stored(string name);
            internal abstract Mode[] Supported(string name);
            internal abstract Trial ProbeTrial(string name,int hz);
            internal abstract int Change(string name,Mode value,bool test);
            internal abstract int Persist(string name,Mode value);
            internal abstract void Wait();
        }
        private static Route Find(Backend api,string id)
        {
            if(id==null || id.Length>=200 || id.Contains("..") || id.Contains(@"\.") ||
                !Regex.IsMatch(id,@"\ADISPLAY\\[A-Z0-9_&.-]+\\[A-Z0-9_&.-]+\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                throw new InvalidOperationException("请选择已连接的监视器。");
            var links=api.Links(id);
            if(links.Length!=1 || String.IsNullOrWhiteSpace(links[0]))
                throw new InvalidOperationException("无法唯一识别所选监视器，请启用并连接后刷新。");
            var active=api.Active();
            var selected=active.Where(x=>Same.Equals(x.Path,links[0])).ToArray();
            if(selected.Length!=1 || !Regex.IsMatch(selected[0].Name??"",@"\A\\\\\.\\DISPLAY[0-9]+\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                throw new InvalidOperationException("无法唯一匹配所选监视器的活动屏幕，请检查显示设置。");
            var route=selected[0];
            // Clones may be exposed as two sources on different adapters.
            // Independent desktop surfaces cannot occupy the same origin.
            if(active.Count(x=>Same.Equals(x.Name,route.Name) || (x.Left==route.Left && x.Top==route.Top))!=1)
                throw new InvalidOperationException("所选监视器正在复制画面，请先在 Windows 中切换为扩展显示。");
            return route;
        }
        // The home screen reports live desktop pixels, even on hardware where a
        // stretch plan cannot be offered. Never enumerate custom modes or try one.
        internal static Mode ReadDesktop(string monitor,string path)
        {
            return ReadDesktopOn(new Windows(),monitor,path);
        }
        internal static Mode ReadDesktopOn(Backend api,string monitor,string path)
        {
            lock(Gate)
            {
                if(monitor==null && path==null) return api.Current(null);
                var route=Find(api,monitor);
                if(!Same.Equals(route.Path,path)) throw new InvalidOperationException("无法核对拉伸屏幕。");
                var current=api.Current(route.Name);
                var after=Find(api,monitor);
                if(!Same.Equals(after.Path,path) || !Same.Equals(after.Name,route.Name))
                    throw new InvalidOperationException("屏幕已变化，请刷新。");
                return current;
            }
        }
        internal sealed class Status
        {
            internal Mode Current;
            internal string Label,Reason;
            internal Status(Mode current,string label,string reason)
            {
                Current=current; Label=label; Reason=reason;
            }
        }
        internal static Status InspectDesktop()
        {
            return InspectDesktopOn(new Windows(),MonitorDevice.List);
        }
        private static Route Primary(Backend api)
        {
            var paths=api.Active();
            var origin=paths.Single(x=>x.Left==0 && x.Top==0);
            if(String.IsNullOrWhiteSpace(origin.Path) ||
                !Regex.IsMatch(origin.Name??"",@"\A\\\\\.\\DISPLAY[0-9]+\z",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) ||
                paths.Count(x=>Same.Equals(x.Name,origin.Name) || Same.Equals(x.Path,origin.Path))!=1)
                throw new InvalidOperationException();
            return origin;
        }
        // With no recovery record, verify the *active primary* against its exact
        // monitor interface and the preferred pixel size reported by Windows.
        // Do not infer native size from the largest supported mode or saved Hz.
        internal static Status InspectDesktopOn(Backend api,Func<MonitorItem[]> list)
        {
            lock(Gate)
            {
                Mode current=new Mode();
                try
                {
                    var route=Primary(api);
                    current=api.Current(route.Name);
                    var item=list().Single(m=>api.DesktopLinks(m).Contains(route.Path,Same));
                    if(item.Problem<0)
                        return new Status(current,"待核对","无法读取主屏设备状态，请刷新后重试。");
                    var preferred=item.Problem==0 ? route.Preferred() : new Mode();
                    var after=Primary(api);
                    if(!Same.Equals(after.Path,route.Path) || !Same.Equals(after.Name,route.Name) ||
                        !current.Matches(api.Current(after.Name)) ||
                        !list().Any(m=>Same.Equals(m.Id,item.Id) && m.Problem==item.Problem))
                        return new Status(new Mode(),"待核对","屏幕连接或显示设置已变化，请刷新。");
                    if(item.Problem!=0)
                        return new Status(current,"显示异常",item.Problem==22 ?
                            "主屏监视器已禁用，请核对设备管理器中的监视器状态。" :
                            "主屏设备报告问题，请在设备管理器中核对监视器。");
                    if(current.X==0 || current.Y==0 || preferred.X==0 || preferred.Y==0 || current.Orientation>3)
                        return new Status(current,"待核对","无法核实主屏首选分辨率，请查看 Windows 显示设置。");
                    bool portrait=current.Orientation==1 || current.Orientation==3;
                    uint width=portrait ? preferred.Y : preferred.X, height=portrait ? preferred.X : preferred.Y;
                    return current.X==width && current.Y==height
                        ? new Status(current,"原生显示","主屏监视器已启用，当前分辨率与 Windows 首选分辨率一致。")
                        : new Status(current,"非原生显示","主屏首选分辨率为 "+width+" × "+height+"，当前设置没有本工具的恢复记录。");
                }
                catch(Exception)
                {
                    // Keep the desktop readout when target identity is ambiguous,
                    // but never label that surface as native or a retained stretch.
                    try { current=api.Current(null); } catch(Exception) { current=new Mode(); }
                    return new Status(current,"待核对","无法核实主屏及首选分辨率，请检查屏幕连接或复制模式后刷新。");
                }
            }
        }
        internal static Status InspectRetained(string id,string path,Mode before,Mode after,bool save,bool enable,int scale)
        {
            return InspectRetainedOn(new Windows(),MonitorDevice.List,n=>NvidiaScale.ForDisplay(n).Original,
                id,path,before,after,save,enable,scale);
        }
        // A retained record is an instruction for recovery, not proof of the current mode.
        // Read both Windows modes on the original route and never change a device on open.
        internal static Status InspectRetainedOn(Backend api,Func<MonitorItem[]> list,Func<string,int> scaling,
            string id,string path,Mode before,Mode after,bool save,bool enable,int scale)
        {
            try
            {
                lock(Gate)
                {
                    var item=list().Single(m=>Same.Equals(m.Id,id));
                    var plan=new ScreenMode(api,id,path,before,after) { persistent=save };
                    var modes=plan.RecoveryRead();
                    var mode=modes.Active;
                    if(item.Problem!=0 && item.Problem!=22)
                        return new Status(mode,"待核对","原监视器的设备状态未知");
                    if(!mode.Matches(modes.Stored))
                        return new Status(mode,"待恢复","当前画面与 Windows 保存的模式不同");
                    if(!mode.Matches(before) && !mode.Matches(after))
                        return new Status(mode,"待核对","分辨率或刷新率已被更改，请核对后恢复");
                    bool original=mode.Matches(before) && item.Problem==0;
                    if(!original && !mode.Matches(after))
                        return new Status(mode,"待恢复","画面已复原，监视器仍被禁用");
                    if(!original && enable && item.Problem==0)
                        return new Status(mode,"待恢复","监视器已启用，画面仍为拉伸模式");
                    if(scale!=0)
                    {
                        int value=scaling(plan.DeviceName);
                        plan.CheckRoute();
                        if(!NvidiaScale.ValidOriginal(value))
                            return new Status(mode,"待核对","无法读取 NVIDIA 缩放");
                        if(value!=(original?scale:1))
                            return new Status(mode,"待恢复","NVIDIA 缩放与预期不同");
                    }
                    return original ? new Status(mode,"已恢复","原设置已匹配，点恢复可复核并清除记录") :
                        new Status(mode,"已保留","拉伸已保留");
                }
            }
            catch(Exception)
            {
                return new Status(new Mode(),"待核对","无法核实原监视器，请检查连接或恢复显示");
            }
        }
        private bool CanTry(Mode[] modes)
        {
            return original.Orientation==0 && modes.Any(x=>x.X>=Width && x.Y>=Height && x.Hz==original.Hz &&
                x.Bits==original.Bits && x.Flags==original.Flags && x.Orientation==original.Orientation);
        }
        private static bool Usable(Mode mode,Mode before)
        {
            return mode.X>=mode.Y && mode.Y>0 && mode.X<=UInt16.MaxValue &&
                mode.Bits==before.Bits && mode.Flags==before.Flags && mode.Orientation==before.Orientation &&
                mode.Hz>=2 && mode.Hz<=before.Hz;
        }
        internal static Mode[] Choices(string id) { return ChoicesOn(new Windows(),id); }
        internal static Mode[] ReplacementChoices(string id,string path,Mode original,Mode retained)
        {
            return ReplacementChoicesOn(new Windows(),id,path,original,retained);
        }
        // While a stretch is retained the active rate may be lower than the
        // original. Use the rate we will restore as the ceiling for the next one.
        internal static Mode[] ReplacementChoicesOn(Backend api,string id,string path,Mode original,Mode retained)
        {
            lock(Gate)
            {
                var current=new ScreenMode(api,id,path,original,retained);
                var live=current.Read();
                if(!ValidSaved(original,retained) || (!live.Matches(original) && !live.Matches(retained)))
                    throw new InvalidOperationException("当前显示与记录不一致，请先恢复显示设置。");
                var list=SelectChoices(api.Supported(current.DeviceName),original);
                if(!current.Read().Matches(live))
                    throw new InvalidOperationException("屏幕配置已变化，请重新选择。");
                return list;
            }
        }
        private static Mode[] SelectChoices(Mode[] modes,Mode current)
        {
            return modes.Where(m=>Usable(m,current) && (m.Resolution!=current.Resolution || m.Resolution==DefaultSize))
                .OrderByDescending(m=>m.Hz).GroupBy(m=>m.Resolution).Select(g=>g.First())
                .OrderByDescending(m=>m.Y).ThenByDescending(m=>m.X).ToArray();
        }
        internal static Mode[] ChoicesOn(Backend api,string id)
        {
            lock(Gate)
            {
                var route=Find(api,id);
                var current=api.Current(route.Name);
                var modes=api.Supported(route.Name);
                if(!ValidOriginal(current) || !modes.Any(m=>m.Matches(current)))
                    throw new InvalidOperationException("请核对原分辨率、刷新率与屏幕方向。");
                var after=Find(api,id);
                if(!Same.Equals(route.Name,after.Name) || !Same.Equals(route.Path,after.Path) ||
                    !api.Current(after.Name).Matches(current))
                    throw new InvalidOperationException("屏幕配置已变化，请重新选择。");
                return SelectChoices(modes,current);
            }
        }
        private ScreenMode(Backend api,string id,string size)
        {
            var route=Find(api,id);
            backend=api;
            monitor=id;
            link=route.Path;
            DeviceName=route.Name;
            original=api.Current(DeviceName);
            if(!ValidOriginal(original))
                throw new InvalidOperationException("请使用横向、逐行显示并确认当前刷新率。");
            var modes=api.Supported(DeviceName);
            if(!modes.Any(x=>x.Matches(original)))
                throw new InvalidOperationException("无法确认原分辨率 "+original+" 仍受支持，未进行切换。");
            var sized=modes.Where(x=>x.Resolution==size).ToArray();
            target=sized.Where(x=>Usable(x,original))
                .OrderByDescending(x=>x.Hz).FirstOrDefault();
            if(size!=DefaultSize && (target.Hz==0 || size==original.Resolution))
                throw new InvalidOperationException("该分辨率与当前相同或已不可用，请重新选择。");
            if(sized.Length==0)
            {
                if(!CanTry(modes)) throw new InvalidOperationException("原屏幕尺寸或方向不适合临时试用 1568 × 1080。");
                CheckRoute();
                trial=api.ProbeTrial(DeviceName,(int)original.Hz);
                if(trial==null || trial.Apply==null || trial.Restore==null)
                    throw new InvalidOperationException("该屏幕不支持临时试用 1568 × 1080。");
                target=original;
                target.X=Width;
                target.Y=Height;
            }
            else if(target.Hz==0)
                throw new InvalidOperationException("所选屏幕未提供 1568 × 1080 且不高于 "+original.Hz+" Hz 的可用模式。");
            if(!Read().Matches(original)) throw new InvalidOperationException("当前显示模式已变化，请刷新后再试。");
            Description=target.Caption;
        }
        internal static ScreenMode Probe(string monitorId,string size=DefaultSize) { return ProbeOn(new Windows(),monitorId,size); }
        internal static ScreenMode ProbeOn(Backend api,string monitorId,string size=DefaultSize)
        {
            lock(Gate) return new ScreenMode(api,monitorId,size);
        }
        // A preview may outlive the monitor list or a driver change. Re-bind the
        // selected instance immediately before use; do not submit even CDS_TEST.
        internal string Preflight(bool save,NvidiaScale scale)
        {
            return PreflightOn(save,MonitorDevice.List,scale);
        }
        internal string PreflightOn(bool save,Func<MonitorItem[]> monitors,NvidiaScale scale)
        {
            var found=monitors().Where(m=>Same.Equals(m.Id,monitor)).ToArray();
            if(found.Length!=1 || found[0].Problem!=0)
                throw new InvalidOperationException("请确认所选监视器已连接并启用，刷新后重试。");
            if(save && IsTrial)
                throw new InvalidOperationException("临时试用无法跨重启保留。请选择系统已有的分辨率。");
            lock(Gate)
            {
                if(!Read().Matches(original))
                    throw new InvalidOperationException("分辨率或刷新率已变化，请重新选择。");
                var available=backend.Supported(DeviceName);
                if(!available.Any(m=>m.Matches(original)) ||
                    (IsTrial ? !CanTry(available) || available.Any(m=>m.Resolution==DefaultSize) :
                        !available.Any(m=>m.Matches(target))))
                    throw new InvalidOperationException("显示器不再支持原模式或所选的 "+Description+"，请重新选择。");
                if(save && !backend.Stored(DeviceName).Matches(original))
                    throw new InvalidOperationException("当前分辨率或刷新率与 Windows 保存的模式不同，请先核对显示设置。");
                if(!Read().Matches(original))
                    throw new InvalidOperationException("屏幕配置已变化，请刷新后重试。");
                CheckRoute();
            }
            string rate=target.Hz==original.Hz ? target.Hz+" Hz" : original.Hz+" Hz 将降至 "+target.Hz+" Hz";
            if(IsTrial) rate+=" 临时试用";
            string scaling=!scale.Supported ? "缩放需手动核对" :
                scale.Original==1 ? "显示器全屏缩放已匹配" : "将切换到显示器全屏缩放";
            return "预检 · 监视器正常 · "+rate+" · "+scaling;
        }
        private static bool ValidOriginal(Mode value)
        {
            return value.X>0 && value.X<=UInt16.MaxValue && value.Y>0 && value.Y<=UInt16.MaxValue &&
                value.Hz>=2 && value.Hz<=UInt16.MaxValue && value.Bits==32 &&
                (value.Flags&2)==0 && (value.Orientation==0 || value.Orientation==2);
        }
        internal static bool ValidSaved(Mode original,Mode target)
        {
            return ValidOriginal(original) && Usable(target,original);
        }
        // Do not probe a new stretch plan or trust a previous display number.
        // Re-bind to the exact saved instance and interface during recovery.
        private ScreenMode(Backend api,string id,string path,Mode before,Mode after)
        {
            if(String.IsNullOrWhiteSpace(path) || path.Length>=128 || !ValidOriginal(before))
                throw new InvalidOperationException("无法核对原显示设备和模式，请检查恢复记录。");
            backend=api;
            monitor=id;
            link=path;
            original=before;
            target=after;
        }
        internal static void RestoreSaved(string monitor,string link,Mode original,Mode target)
        {
            RestoreSavedOn(new Windows(),monitor,link,original,target);
        }
        internal static void RestoreSavedOn(Backend api,string monitor,string link,Mode original,Mode target)
        {
            if(!ValidSaved(original,target)) throw new InvalidOperationException("拉伸恢复记录中的显示模式无效。");
            lock(Gate) new ScreenMode(api,monitor,link,original,target).RestorePending(null);
        }
        internal static void RestorePersistent(string monitor,string link,Mode original,Mode target)
        {
            RestorePersistentOn(new Windows(),monitor,link,original,target);
        }
        internal static void RestorePersistentOn(Backend api,string monitor,string link,Mode original,Mode target)
        {
            if(!ValidSaved(original,target)) throw new InvalidOperationException("拉伸恢复记录中的显示模式无效。");
            lock(Gate)
            {
                var plan=new ScreenMode(api,monitor,link,original,target) { persistent=true };
                plan.RestorePending(null);
            }
        }
        internal static string VerifiedName(string monitor,string link,Mode original,bool persistent=false)
        {
            return VerifiedNameOn(new Windows(),monitor,link,original,persistent);
        }
        // Fresh read after a failed restore. A driver may have changed the desktop
        // without persisting it or vice versa. Do not mutate either during diagnosis.
        internal static string RecoveryInfo(string monitor,string link,Mode original,bool persistent)
        {
            return RecoveryInfoOn(new Windows(),monitor,link,original,persistent);
        }
        internal static string RecoveryOutput(string monitor,string link)
        {
            lock(Gate)
            {
                var current=Find(new Windows(),monitor);
                if(!Same.Equals(current.Path,link)) throw new InvalidOperationException("原显示路径已变化。");
                return current.Name;
            }
        }
        internal static string RecoveryInfoOn(Backend api,string monitor,string link,Mode original,bool persistent)
        {
            lock(Gate)
            {
                var current=new ScreenMode(api,monitor,link,original,original) { persistent=persistent }.RecoveryRead();
                return "分辨率　"+Detail(original.Resolution,current.Active.Resolution,current.Stored.Resolution)+
                    "\n刷新率　"+Detail(original.Hz+" Hz",current.Active.Hz+" Hz",current.Stored.Hz+" Hz");
            }
        }
        private static string Detail(string desired,string active,string stored)
        {
            return active==desired && stored==desired ? "已恢复 "+desired :
                "待核对　原 "+desired+"，当前 "+active+(stored==active?"":"，已保存 "+stored);
        }
        internal static string VerifiedNameOn(Backend api,string monitor,string link,Mode original,bool persistent=false)
        {
            lock(Gate)
            {
                var saved=new ScreenMode(api,monitor,link,original,original) { persistent=persistent };
                if(!saved.RecoveryRead().Matches(original))
                    throw new InvalidOperationException("未确认原分辨率和刷新率已恢复，请核对显示设置后重试。");
                return saved.DeviceName;
            }
        }
        private void CheckRoute()
        {
            var route=Find(backend,monitor);
            if(!Same.Equals(route.Path,link) || (DeviceName!=null && !Same.Equals(route.Name,DeviceName)))
                throw new InvalidOperationException("监视器对应的屏幕已变化，请重新检查显示设置。");
            if(DeviceName==null) DeviceName=route.Name;
        }
        private Mode Read()
        {
            CheckRoute();
            return backend.Current(DeviceName);
        }
        internal void VerifyTarget()
        {
            lock(Gate) CheckRoute();
        }
        internal void VerifyApplied()
        {
            lock(Gate)
                if(!RecoveryRead().Matches(target))
                    throw new InvalidOperationException("屏幕未保持 "+Description+"，已停止后续操作。");
        }
        private void Test(Mode desired,Mode before)
        {
            CheckRoute();
            if(!backend.Supported(DeviceName).Any(x=>x.Matches(desired)) ||
                backend.Change(DeviceName,desired,true)!=0)
                throw new InvalidOperationException("Windows 未通过 "+desired+" 的显示模式检查。");
            if(!RecoveryRead().Matches(before))
                throw new InvalidOperationException("当前显示模式发生变化，请刷新后重试。");
        }
        private void ApplyTarget(ref Mode? partial)
        {
            if(IsTrial)
            {
                trialOpen=true;
                trial.Apply();
            }
            else
            {
                int result=persistent ? backend.Persist(DeviceName,target) : backend.Change(DeviceName,target,false);
                if(result!=0) throw new InvalidOperationException("Windows 未能切换到 "+target+"（代码 "+result+"）。");
            }
            // Roll back a partial driver result only in this same failed Apply
            // call, and only if it was present continuously from the first read.
            // Never claim unrelated display changes during persistent setup.
            int stable=0;
            for(int i=0;i<Attempts;i++)
            {
                if(i!=0) backend.Wait();
                var current=RecoveryRead();
                if(!persistent && i==0) partial=current.Active;
                if(partial.HasValue && !current.Active.Matches(partial.Value)) partial=null;
                stable=current.Matches(target) ? stable+1 : 0;
                if(stable>=(persistent?2:1)) return;
            }
            throw new InvalidOperationException("未能确认显示模式已切换到 "+target+"。");
        }
        internal void Apply() { ApplyMode(false); }
        internal void ApplyPersistent() { ApplyMode(true); }
        private void ApplyMode(bool save)
        {
            lock(Gate)
            {
                if(pending) throw new InvalidOperationException("请先恢复原分辨率。");
                if(save && IsTrial) throw new InvalidOperationException("临时试用分辨率无法保存到下次登录。");
                persistent=save;
                if(!RecoveryRead().Matches(original))
                    throw new InvalidOperationException(save ? "当前分辨率或刷新率与 Windows 保存的模式不同，请先核对显示设置。" :
                        "当前显示模式已变化，请刷新后再试。");
                if(original.Matches(target)) return;
                Test(original,original);
                if(IsTrial)
                {
                    var modes=backend.Supported(DeviceName);
                    if(!CanTry(modes) || modes.Any(x=>x.X==Width && x.Y==Height) || !Read().Matches(original))
                        throw new InvalidOperationException("显示模式已变化，请刷新后重试。");
                }
                else Test(target,original);
                pending=true;
                Mode? partial=null;
                try { ApplyTarget(ref partial); }
                catch(Exception e)
                {
                    try { RestorePending(partial); }
                    catch(Exception recovery) { throw new InvalidOperationException(e.Message+" "+recovery.Message,e); }
                    throw;
                }
            }
        }
        private struct State
        {
            internal Mode Active,Stored;
            internal bool Matches(Mode mode) { return Active.Matches(mode) && Stored.Matches(mode); }
            internal bool Matches(State other) { return Active.Matches(other.Active) && Stored.Matches(other.Stored); }
        }
        private State RecoveryRead()
        {
            var current=Read();
            var stored=persistent ? backend.Stored(DeviceName) : current;
            // Re-enabling a monitor can rebuild the desktop path during the
            // settings query. Never accept the result for a different source.
            CheckRoute();
            return new State { Active=current, Stored=stored };
        }
        private void Recover(Mode? partial)
        {
            // One bounded poll budget for path discovery, preflight and final
            // verification. Require two consecutive samples on the exact path.
            State? previous=null;
            bool verifyOnly=false,persistAttempted=false;
            InvalidOperationException issue=null;
            for(int i=0;i<Attempts;i++)
            {
                if(i!=0) backend.Wait();
                State now;
                try { now=RecoveryRead(); }
                catch(InvalidOperationException e)
                {
                    issue=e;
                    previous=null;
                    partial=null;
                    continue;
                }
                if(partial.HasValue && !now.Active.Matches(partial.Value)) partial=null;
                if(!previous.HasValue || !previous.Value.Matches(now))
                {
                    previous=now;
                    continue;
                }
                if(!trialOpen && now.Matches(original)) return;
                if(!now.Active.Matches(original) && !now.Active.Matches(target) && !partial.HasValue)
                {
                    issue=new InvalidOperationException("检测到其他显示模式 "+now.Active+"，已保留当前设置。");
                    continue;
                }
                bool save=persistent && !now.Stored.Matches(original);
                if(save && !now.Stored.Matches(target))
                {
                    issue=new InvalidOperationException("Windows 保存的显示模式已变化，已保留当前设置。");
                    continue;
                }
                // Leave room to verify the result. No repeated write on timeout.
                if(verifyOnly || (save && persistAttempted) || i>=Attempts-2) continue;
                previous=null;
                if(trialOpen)
                {
                    // Revert a trial once, even when Windows already shows the
                    // original mode. A failed revert is retained for manual retry.
                    trial.Restore();
                    trialOpen=false;
                    partial=null;
                    continue;
                }
                Mode desired;
                try
                {
                    // Never submit saved DEVMODE bytes. Use the current driver's
                    // exact enumerated mode, including its native structure size.
                    desired=backend.Supported(DeviceName).FirstOrDefault(x=>x.Matches(original));
                    if(!desired.Matches(original))
                    {
                        issue=new InvalidOperationException("屏幕暂未提供原显示模式。");
                        continue;
                    }
                    if(!RecoveryRead().Matches(now)) { partial=null; continue; }
                    int test=backend.Change(DeviceName,desired,true);
                    // The OS can restore the desktop during CDS_TEST. Start
                    // sampling again rather than treating that as a failure or
                    // writing based on a stale mode or device mapping.
                    if(!RecoveryRead().Matches(now)) { partial=null; continue; }
                    if(test!=0)
                    {
                        // A rejected preflight is never retried as a write.
                        // Allow Windows to finish on its own or wait for retry.
                        verifyOnly=true;
                        issue=new InvalidOperationException("Windows 未通过 "+original+" 的显示模式检查。");
                        continue;
                    }
                }
                catch(InvalidOperationException e)
                {
                    issue=e;
                    partial=null;
                    continue;
                }
                // A driver may save the original for next login without changing
                // the desktop. Allow a single dynamically applied fallback once
                // the saved state is proven original. Never persist twice.
                if(save) persistAttempted=true;
                else verifyOnly=true;
                int result=save ? backend.Persist(DeviceName,desired) : backend.Change(DeviceName,desired,false);
                issue=result==0 ? null : new InvalidOperationException("Windows 未能恢复原显示模式（代码 "+result+"）。");
            }
            throw issue??new InvalidOperationException("显示模式尚未稳定。");
        }
        private void RestorePending(Mode? partial)
        {
            try
            {
                Recover(partial);
                pending=false;
            }
            catch(Exception e)
            {
                throw new InvalidOperationException("未确认恢复 "+original+"，请重试或在 Windows 显示设置中恢复。"+e.Message,e);
            }
        }
        internal void Restore()
        {
            lock(Gate) if(pending) RestorePending(null);
        }

        private sealed class Windows : Backend
        {
            // Resolve the opaque interface path for the exact instance. Neither
            // display number, friendly name nor EDID model identifies a monitor.
            private static readonly Guid MonitorInterface=new Guid("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7");
            [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern uint CM_Get_Device_Interface_ListW(ref Guid cls,string id,[Out] char[] data,uint size,uint flags);
            internal override string[] Links(string id) { return Interfaces(id,0); }
            internal override string[] DesktopLinks(MonitorItem item)
            {
                // CM_GET_DEVICE_INTERFACE_LIST_ALL_DEVICES includes a disabled
                // interface. Only used for a read-only check on a present node.
                return Interfaces(item.Id,item.Problem==0 ? 0u : 1u);
            }
            private static string[] Interfaces(string id,uint flags)
            {
                var cls=MonitorInterface;
                var data=new char[4096];
                if(CM_Get_Device_Interface_ListW(ref cls,id,data,(uint)data.Length,flags)!=0)
                    throw new InvalidOperationException("无法读取监视器的设备接口。");
                return new string(data).Split(new[]{'\0'},StringSplitOptions.RemoveEmptyEntries);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct Endpoint { internal uint Low,High,Id; }
            [StructLayout(LayoutKind.Explicit,Size=72)]
            private struct PathInfo
            {
                [FieldOffset(0)] internal Endpoint Source;
                [FieldOffset(12)] internal uint SourceIndex;
                [FieldOffset(20)] internal Endpoint Target;
                [FieldOffset(60)] internal uint Available;
                [FieldOffset(68)] internal uint Flags;
            }
            [StructLayout(LayoutKind.Explicit,Size=64)]
            private struct ModeInfo
            {
                [FieldOffset(0)] internal uint Kind;
                [FieldOffset(28)] internal int Left;
                [FieldOffset(32)] internal int Top;
            }
            [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
            private struct SourceName
            {
                internal uint Type,Size;
                internal Endpoint Source;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] internal string Name;
            }
            [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
            private struct TargetName
            {
                internal uint Type,Size;
                internal Endpoint Target;
                internal uint Flags,Technology,Edid,Connector;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)] internal string Friendly;
                [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] internal string Path;
            }
            [DllImport("user32.dll",ExactSpelling=true)]
            private static extern int GetDisplayConfigBufferSizes(uint flags,out uint paths,out uint modes);
            [DllImport("user32.dll",ExactSpelling=true)]
            private static extern int QueryDisplayConfig(uint flags,ref uint count,[Out] PathInfo[] paths,
                ref uint modeCount,[Out] ModeInfo[] modes,IntPtr topology);
            [DllImport("user32.dll",ExactSpelling=true)]
            private static extern int DisplayConfigGetDeviceInfo(ref SourceName source);
            [DllImport("user32.dll",ExactSpelling=true)]
            private static extern int DisplayConfigGetDeviceInfo(ref TargetName target);
            // DISPLAYCONFIG_TARGET_PREFERRED_MODE on x64. Leave the full
            // 48-byte signal descriptor at offset 32 for the system to fill.
            [StructLayout(LayoutKind.Explicit,Size=80)]
            private struct PreferredMode
            {
                [FieldOffset(0)] internal uint Type;
                [FieldOffset(4)] internal uint Size;
                [FieldOffset(8)] internal Endpoint Target;
                [FieldOffset(20)] internal uint Width;
                [FieldOffset(24)] internal uint Height;
            }
            [DllImport("user32.dll",ExactSpelling=true)]
            private static extern int DisplayConfigGetDeviceInfo(ref PreferredMode query);
            private static Mode Preferred(Endpoint endpoint)
            {
                var query=new PreferredMode { Type=3,Size=(uint)Marshal.SizeOf(typeof(PreferredMode)),Target=endpoint };
                return DisplayConfigGetDeviceInfo(ref query)==0 ? new Mode { X=query.Width,Y=query.Height } : new Mode();
            }
            internal override Route[] Active()
            {
                const uint ActiveOnly=2;
                uint count,modeCount;
                if(GetDisplayConfigBufferSizes(ActiveOnly,out count,out modeCount)!=0 || count==0 || count>1024 || modeCount>4096)
                    throw new InvalidOperationException("无法读取 Windows 显示设备列表。");
                var paths=new PathInfo[count];
                var modes=new ModeInfo[modeCount];
                if(QueryDisplayConfig(ActiveOnly,ref count,paths,ref modeCount,modes,IntPtr.Zero)!=0)
                    throw new InvalidOperationException("无法核实当前屏幕连接，请刷新。");
                var routes=new Route[count];
                for(int i=0;i<count;i++)
                {
                    var p=paths[i];
                    var source=new SourceName {Type=1,Size=(uint)Marshal.SizeOf(typeof(SourceName)),Source=p.Source};
                    var target=new TargetName {Type=2,Size=(uint)Marshal.SizeOf(typeof(TargetName)),Target=p.Target};
                    if((p.Flags&1)==0 || p.Available==0 || p.SourceIndex>=modeCount || modes[p.SourceIndex].Kind!=1 ||
                        DisplayConfigGetDeviceInfo(ref source)!=0 ||
                        DisplayConfigGetDeviceInfo(ref target)!=0 || String.IsNullOrEmpty(source.Name))
                        throw new InvalidOperationException("无法核实全部活动屏幕的显示路径。");
                    routes[i]=new Route { Name=source.Name,Path=target.Path,Preferred=()=>Preferred(p.Target),
                        Left=modes[p.SourceIndex].Left, Top=modes[p.SourceIndex].Top };
                }
                return routes;
            }

            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern bool EnumDisplaySettingsW(string name,int index,ref Mode value);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
            private static extern int ChangeDisplaySettingsExW(string name,ref Mode value,IntPtr hwnd,uint flags,IntPtr extra);
            internal override Mode Current(string name)
            {
                var value=new Mode {Size=220};
                if(!EnumDisplaySettingsW(name,-1,ref value))
                    throw new InvalidOperationException("无法读取屏幕当前分辨率。");
                return value;
            }
            internal override Mode Stored(string name)
            {
                const int RegistrySettings=-2;
                var value=new Mode {Size=220};
                if(!EnumDisplaySettingsW(name,RegistrySettings,ref value))
                    throw new InvalidOperationException("无法读取 Windows 保存的显示模式。");
                return value;
            }
            internal override Mode[] Supported(string name)
            {
                var values=new List<Mode>();
                for(int index=0;index<16384;index++)
                {
                    var value=new Mode {Size=220};
                    if(!EnumDisplaySettingsW(name,index,ref value)) return values.ToArray();
                    values.Add(value);
                }
                throw new InvalidOperationException("显示模式列表异常，无法确认支持的刷新率。");
            }
            internal override int Change(string name,Mode value,bool test)
            {
                const uint TestOnly=2;
                return Submit(name,value,test ? TestOnly : 0);
            }
            internal override int Persist(string name,Mode value)
            {
                const uint UpdateRegistry=1; // Current user only. No CDS_GLOBAL.
                return Submit(name,value,UpdateRegistry);
            }
            private static int Submit(string name,Mode value,uint flags)
            {
                // DM_BITSPERPEL | DM_PELSWIDTH | DM_PELSHEIGHT | DM_DISPLAYFLAGS | DM_DISPLAYFREQUENCY
                value.Fields=0x007C0000;
                return ChangeDisplaySettingsExW(name,ref value,IntPtr.Zero,flags,IntPtr.Zero);
            }
            internal override Trial ProbeTrial(string name,int hz)
            {
                var custom=NvidiaTrial.Probe(name,hz);
                return new Trial {Apply=custom.Apply,Restore=custom.Restore};
            }
            internal override void Wait() { Thread.Sleep(125); }
        }
    }
}
