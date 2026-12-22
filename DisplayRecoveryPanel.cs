using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private bool retainedExit;
        private DisplayRecord savedDisplay;
        private string displayProblem;

        private bool RefreshDisplayRecord()
        {
            savedDisplay=null;
            displayProblem=null;
            try { savedDisplay=DisplayRecord.Read(); }
            catch(Exception e) { displayProblem=e.Message; }
            PresentDisplayRecord(savedDisplay,displayProblem);
            return savedDisplay!=null || displayProblem!=null;
        }
        private void PresentDisplayRecord(DisplayRecord record,string problem)
        {
            RefreshScreenSummary(record,problem);
            bool found=record!=null || problem!=null;
            Get<Border>("DisplayRecovery").Visibility=found ? Visibility.Visible : Visibility.Collapsed;
            Get<TextBlock>("RetainedSummary").Foreground=problem!=null ? Alert : Muted;
            Get<TextBlock>("RetainedSummary").Text=problem!=null ? "上次的拉伸恢复记录需要核对" :
                record!=null ?  "正在核对拉伸    原设置 "+record.Original : "";
            Get<Button>("UndoStretch").Content=problem!=null ? "查看原因" : "恢复显示设置";
            Get<Button>("Stretch").Content=found ? "拉伸与恢复" : "4:3 拉伸";
            SizeHome();
        }
        private bool CanMoveDisplayData(Window owner)
        {
            if(!RefreshDisplayRecord()) return true;
            MessageBox.Show(owner,"请先在首页恢复显示设置，避免丢失上次拉伸的恢复记录。","已保留拉伸",
                MessageBoxButton.OK,MessageBoxImage.Information);
            return false;
        }

        private static string DisplayChecks(DisplayRecord saved)
        {
            return RetainedDisplay.Checks(
                ()=>MonitorDevice.VerifyEnabled(saved.Monitor),
                ()=>ScreenMode.RecoveryInfo(saved.Monitor,saved.Link,saved.Original,saved.Persistent),
                saved.Scale==0 ? null : new Func<bool>(delegate {
                    string output=ScreenMode.RecoveryOutput(saved.Monitor,saved.Link);
                    var scale=NvidiaScale.ForDisplay(output);
                    if(!scale.Supported || output!=ScreenMode.RecoveryOutput(saved.Monitor,saved.Link))
                        throw new InvalidOperationException("无法核对原显卡输出。");
                    return scale.Original==saved.Scale;
                }));
        }
        private static void RecoverDisplay(DisplayRecord saved)
        {
            if(saved==null || !saved.Matches(DisplayRecord.Read()))
                throw new InvalidOperationException("恢复记录有变化，请刷新后重试。");
            try
            {
                RetainedDisplay.Recover(
                    saved.Enable ? new Action(()=>MonitorDevice.Set(saved.Monitor,true)) : null,
                    delegate {
                        if(saved.Persistent) ScreenMode.RestorePersistent(saved.Monitor,saved.Link,saved.Original,saved.Target);
                        else ScreenMode.RestoreSaved(saved.Monitor,saved.Link,saved.Original,saved.Target);
                    },
                    saved.Scale==0 ? null : new Action(()=>NvidiaScale.RestoreSaved(
                        ScreenMode.VerifiedName(saved.Monitor,saved.Link,saved.Original,saved.Persistent),saved.Scale)),
                    delegate {
                        MonitorDevice.VerifyEnabled(saved.Monitor);
                        var output=ScreenMode.VerifiedName(saved.Monitor,saved.Link,saved.Original,saved.Persistent);
                        if(saved.Scale!=0)
                        {
                            if(NvidiaScale.ForDisplay(output).Original!=saved.Scale)
                                throw new InvalidOperationException("未确认 NVIDIA 已恢复原缩放。");
                            if(ScreenMode.VerifiedName(saved.Monitor,saved.Link,saved.Original,saved.Persistent)!=output)
                                throw new InvalidOperationException("显卡输出已变化，请重试。");
                        }
                        saved.Delete();
                    });
            }
            catch(Exception error)
            {
                throw new InvalidOperationException(DisplayChecks(saved)+"\n\n"+error.Message,error);
            }
        }

        // Standalone Start menu action. No main window, mode change, launch or update check.
        internal static void RestoreFromShortcut()
        {
            string message;
            bool failed=false;
            try
            {
                if(!InstallLocation.IsInstalled)
                    throw new InvalidOperationException("请使用当前安装目录对应的开始菜单快捷方式。");
                var record=RetainedDisplay.RestoreFromShortcut<DisplayRecord>(DisplayRecord.Read,RecoverDisplay);
                message=record==null ? "当前账户没有待恢复的拉伸记录。未更改显示设置。" :
                    "已恢复原显示设置　"+record.Original;
            }
            catch(Exception e)
            {
                failed=true;
                message="未确认显示设置已恢复。\n\n"+e.Message+
                    "\n\n请核对原监视器连接后重试。必要时在设备管理器中启用原监视器，再检查分辨率和显卡缩放。";
            }
            MessageBox.Show(message,"恢复显示设置",MessageBoxButton.OK,
                failed ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        // A request from another process can only open the review UI.
        // Never queue a device write behind an in-progress switch or a modal dialog.
        internal void OpenDisplayRecovery()
        {
            if(!BringBack())
            {
                if(!closed) SetMessage("请先完成当前操作，再恢复显示设置。",false);
                return;
            }
            if(!RefreshDisplayRecord())
            {
                SetMessage("当前账户没有待恢复的拉伸记录。未更改显示设置。",false);
                return;
            }
            try { RecoverySheet(savedDisplay,displayProblem).ShowDialog(); }
            finally { if(!closed) RefreshDisplayRecord(); }
        }

        // From the home screen the normal path needs just one click.
        private async Task RestoreHome()
        {
            if(busy) return;
            var saved=savedDisplay;
            if(saved==null) { await ShowStretch(); return; }
            SetBusy(true);
            applying=true;
            Get<Button>("UndoStretch").Content="正在恢复…";
            try
            {
                await Task.Run(()=>RecoverDisplay(saved));
                if(!closed) DisplayRecovered(saved);
            }
            catch(Exception e)
            {
                if(!closed) RecoverySheet(saved,e.Message).ShowDialog();
            }
            finally
            {
                applying=false;
                if(!closed) { RefreshDisplayRecord(); SetBusy(false); }
            }
        }

        private void DisplayRecovered(DisplayRecord record)
        {
            notice="显示设置已恢复　"+record.Original;
            SetMessage(notice,false);
        }

        private Window RecoverySheet(DisplayRecord record,string problem)
        {
            var body=new StackPanel();
            var dialog=Sheet("恢复显示设置",record==null ? "无法核对上次保存的设置。" :
                "原设置　"+record.Original+"。仅恢复上次拉伸所用的监视器。",body,null);
            var info=Line(problem??"已保留拉伸。关闭此窗口不会改变画面。",problem==null?Muted:Alert);
            body.Children.Add(info);
            var restoreDisplay=Command("恢复原显示设置",delegate {},true);
            restoreDisplay.Margin=new Thickness(0,15,0,5);
            if(record!=null) body.Children.Add(restoreDisplay);
            var forget=Command("已手动恢复，清除记录…",delegate {});
            forget.Margin=new Thickness(0,8,0,0);
            body.Children.Add(forget);
            var hint=Line("若无法自动恢复，可先在设备管理器启用原监视器，再核对 Windows 分辨率、刷新率和显卡缩放。",Muted);
            hint.Margin=new Thickness(0,8,0,0);
            body.Children.Add(hint);
            bool working=false;
            dialog.Closing+=delegate(object sender,System.ComponentModel.CancelEventArgs args) { if(working) args.Cancel=true; };
            restoreDisplay.Click+=async delegate {
                if(working || record==null) return;
                working=true;
                restoreDisplay.IsEnabled=forget.IsEnabled=false;
                info.Text="正在恢复显示设置…";
                try
                {
                    await Task.Run(()=>RecoverDisplay(record));
                    DisplayRecovered(record);
                    working=false;
                    dialog.Close();
                }
                catch(Exception e)
                {
                    info.Foreground=Alert;
                    info.Text=e.Message;
                    restoreDisplay.Content="重试恢复显示设置";
                }
                finally { working=false; restoreDisplay.IsEnabled=forget.IsEnabled=true; }
            };
            forget.Click+=delegate {
                if(working || MessageBox.Show(dialog,
                    "已手动恢复监视器、分辨率和缩放？清除后无法再从这条记录恢复。当前显示设置不会改变。",
                    "清除拉伸恢复记录",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
                try
                {
                    if(record==null) DisplayRecord.ForgetInvalid();
                    else record.Delete();
                    dialog.Close();
                }
                catch(Exception e) { info.Foreground=Alert; info.Text=e.Message; }
            };
            return dialog;
        }
    }
}
