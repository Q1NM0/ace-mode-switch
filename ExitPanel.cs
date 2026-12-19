using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private CancellationTokenSource exitWait;
        private bool CanAssist
        {
            get { return selected.HasValue && state != null && ExitAssist.Available(selected.Value,Current,state.Components); }
        }

        private Window ExitReview(List<ExitTarget> targets, List<ExitTarget> approved)
        {
            var body = new StackPanel();
            var boxes = new List<CheckBox>();
            bool launcherOnly = targets.Count == 1 && !targets[0].Game && !targets[0].Shared && !targets[0].OnlineOnly && !targets[0].Special &&
                state.Components.GameProcesses>0 &&
                state.Components.CountAt(targets[0].Path)==state.Components.GameProcesses;
            bool optional = !CanAssist && targets.All(t=>t.Shared || t.Special);
            bool hasTray = targets.Any(t => t.Tray);
            if (targets.Count > 0)
            {
                body.Children.Add(Line("选择要退出的程序",Ink,true));
                foreach (var target in targets)
                {
                    var label = Line((target.Shared ? "共享平台　" : target.Game ? "游戏　" : target.Tray ? "托盘启动器　" : "启动器　") + target.Name,Ink,true);
                    var info = new StackPanel();
                    info.Children.Add(label);
                    var file = Line(System.IO.Path.GetFileName(target.Path) + "   ·   PID " + target.Pid,Muted);
                    file.FontSize = 12;
                    info.Children.Add(file);
                    if (target.OnlineOnly) info.Children.Add(Line("在线适配　·　请确认后勾选",Muted));
                    if (target.Special) info.Children.Add(Line("已核对启动器签名　·　请确认后勾选",Muted));
                    var box = new CheckBox { Content=info, ToolTip=target.Path, IsChecked=launcherOnly,
                        VerticalContentAlignment=VerticalAlignment.Center, Margin=new Thickness(0,12,0,2),
                        Padding=new Thickness(7,0,0,0) };
                    System.Windows.Automation.AutomationProperties.SetName(box,label.Text);
                    boxes.Add(box);
                    body.Children.Add(box);
                }
                if (targets.Any(t => t.Game)) Note(body,"请先结束对局、保存进度。游戏默认不勾选。",true);
                if (targets.Any(t=>t.Shared)) Note(body,"WeGame 可保留。退出可能中断下载或其他游戏，请先确认没有任务。",true);
                if (hasTray) Note(body,"将通过托盘菜单选择「退出」。若弹出确认框，请自行确认。",false);
            }
            else if (state.Components.GameActive)
                body.Children.Add(Line("没有可核实的游戏或启动器窗口。请在程序内正常退出，助手会自动复查。",Ink));
            else
                body.Children.Add(Line("游戏窗口已关闭，仍有组件在运行。可以等待它自行结束。",Ink));
            if (state.Components.GameActive)
                Note(body,"ACE 托盘可以保留。未列出的启动器请从它的托盘菜单退出。",false);
            Note(body,optional ? "不勾选可直接继续。请求退出后会复查，最长等待约 30 秒。" :
                "最多等待 30 秒，可以随时停止。检查通过后再确认模式变更。",false);
            Button ok = null;
            string subtitle = "准备切换到" + Engine.Name(selected.Value) +
                (targets.Count > 0 ? "。只向勾选的程序发送一次退出请求。" : "。本次只等待并检查运行状态。");
            var dialog = Sheet("协助退出",subtitle,body,"仅等待退出",button => ok=button);
            Action update = () => {
                int n = boxes.Count(x => x.IsChecked == true);
                ok.Content = n == 0 ? (optional ? "保留并继续" : "仅等待退出") : "请求退出 " + n + " 个程序";
            };
            foreach (var box in boxes)
            {
                box.Checked += delegate { update(); };
                box.Unchecked += delegate { update(); };
            }
            update();
            dialog.Closed += delegate {
                if (dialog.DialogResult != true) return;
                for (int i = 0; i < boxes.Count; ++i)
                    if (boxes[i].IsChecked == true) approved.Add(targets[i]);
            };
            return dialog;
        }

        private async Task<bool> PrepareSwitch(Mode target)
        {
            SetBusy(true);
            notice = null;
            SetMessage("正在复查占用和可正常关闭的窗口…",false);
            try
            {
                var before = await Task.Run(() => Engine.Inspect());
                if (closed) return false;
                Display(before);
                if (!CanAssist && !CanApply) return false;
                bool optional=!CanAssist;
                if (optional && target!=Mode.Daily) return CanApply;
                var choices = await Task.Run(() => ExitWindows.Find(before.Components.GameActive,target==Mode.Daily,
                    before.Components.ActiveGamePaths));
                if (closed) return false;
                if (optional && choices.Count==0) return CanApply;
                var approved = new List<ExitTarget>();
                Window.Cursor = null;
                if (ExitReview(choices,approved).ShowDialog() != true || closed) return false;
                if (optional && approved.Count==0) return CanApply;
                using (var cancel = new CancellationTokenSource())
                {
                    exitWait = cancel;
                    apply.IsEnabled = true;
                    apply.Content = "停止等待";
                    SetMessage(approved.Count == 0 ? "正在等待退出…" : "正在核对所选程序并请求正常退出…",false);
                    Action<string> progress = text => Window.Dispatcher.BeginInvoke(new Action(delegate {
                        if (!closed && exitWait == cancel && !cancel.IsCancellationRequested) SetMessage(text,false);
                    }));
                    ExitResult result;
                    using (var requests = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token))
                    {
                        requests.CancelAfter(30000);
                        result = await Task.Run(() => ExitAssist.Run(target,approved,cancel.Token,
                            ComponentReport.Inspect,item => ExitWindows.Request(item,requests.Token),progress,
                            platformOpen:ExitWindows.StillOpen));
                    }
                    if (closed) return false;
                    if (result == ExitResult.Cancelled || cancel.IsCancellationRequested)
                    {
                        SetMessage("已停止等待，模式未更改。已发出的关闭请求无法撤回。",false);
                        return false;
                    }
                    SetMessage("正在重新核对模式和启动设置…",false);
                    var after = await Task.Run(() => Engine.Inspect());
                    if (closed) return false;
                    Display(after);
                    if (cancel.IsCancellationRequested) { SetMessage("已停止等待，模式未更改。",false); return false; }
                    if (result != ExitResult.Ready)
                    {
                        if (result == ExitResult.TimedOut)
                        {
                            var pending=approved.FirstOrDefault(t=>t.Tray && (t.Shared || t.Special ? ExitWindows.StillOpen(t) :
                                after.Components.CountAt(t.Path)>0));
                            SetMessage("等待超时，模式未更改。" + (pending==null ? ExitAssist.Remaining(after.Components,target) :
                                "请从托盘手动退出 " + pending.Name + "，再刷新。"),false);
                        }
                        else if (CanApply) SetMessage("本次等待已结束。请核对变更后再应用。",false);
                        return false;
                    }
                    return CanApply;
                }
            }
            catch (Exception e)
            {
                if (!closed) SetMessage(Engine.PermissionFailure(e) ? Engine.DeniedStatus :
                    "协助退出未完成，模式未更改。请在程序内退出后刷新状态。",true);
                return false;
            }
            finally
            {
                exitWait = null;
                if (!closed)
                {
                    if (Object.Equals(apply.Content,"停止等待")) apply.Content = "协助退出…";
                    SetBusy(false);
                }
            }
        }

    }
}
