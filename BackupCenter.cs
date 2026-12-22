using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace LocalAceSwitch
{
    internal sealed partial class ModeWindow
    {
        private void ShowBackupCenter()
        {
            ShowBackupCenterFrom(Window);
        }
        private void ShowBackupCenterFrom(Window owner)
        {
            var panel = BackupCenterWindow();
            panel.Owner = owner;
            panel.ShowDialog();
        }

        // Reading the original encrypted settings also checks their protection
        // and record format. Restoring settings remains a separate, confirmed action.
        private void OriginalBackupCard(StackPanel rows)
        {
            var card = new StackPanel();
            card.Children.Add(Line("当前账户  ·  原设置备份",Ink,true));
            try
            {
                if (!InstallLocation.IsInstalled)
                    card.Children.Add(Line("请从已安装的程序查看当前账户的加密备份。",Muted));
                else
                {
                    var created = Baseline.CreatedLocal(new SystemStore());
                    if (created.HasValue)
                        card.Children.Add(Line(created.Value.ToString("yyyy-MM-dd HH:mm") + "    加密备份已通过读取校验",Accent));
                    else card.Children.Add(Line("尚未创建。首次修改模式或游戏自启时会自动备份。",Muted));
                }
            }
            catch (Exception)
            {
                card.Children.Add(Line("无法核对当前备份，请检查数据位置、当前账户和访问权限。",Alert));
            }
            card.Children.Add(Line("可在「设置与卸载」预览并恢复本工具改过的启动设置。",Muted));
            rows.Children.Add(new Border { Child = card, Background = ColorOf("#F4F7F9"),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(14,10,14,11) });
        }

        private void LastSwitchCard(StackPanel rows,Func<Task> preview)
        {
            var card=new DockPanel { Margin=new Thickness(0,14,0,5) };
            var text=new StackPanel();
            var undo=Command("撤销上次切换",delegate {});
            undo.Name="UndoLastSwitch";
            undo.IsEnabled=false;
            undo.Margin=new Thickness(10,0,0,0);
            undo.VerticalAlignment=VerticalAlignment.Center;
            undo.Click+=async delegate { if(undo.IsEnabled) await preview(); };
            DockPanel.SetDock(undo,Dock.Right);
            card.Children.Add(undo);
            text.Children.Add(Line("上次模式切换",Ink,true));
            try
            {
                DateTime? date=InstallLocation.IsInstalled ? Baseline.SwitchTime(new SystemStore()) : null;
                undo.IsEnabled=date.HasValue;
                text.Children.Add(Line(date.HasValue ?
                    date.Value.ToString("yyyy-MM-dd HH:mm")+"   ·   确认前可预览" :
                    "从 4.28 起，成功切换后只保留最近一次。",Muted));
            }
            catch(Exception)
            {
                text.Children.Add(Line("无法核对本机账户的上次切换记录。",Alert));
            }
            card.Children.Add(text);
            rows.Children.Add(card);
        }

        private Window UndoReview(Window owner,Plan plan,DisplayRecord display,string problem)
        {
            var list=new StackPanel();
            bool ready=plan.UndoMode.HasValue && plan.Issues.Count==0 && plan.Edits.Count>0;
            if(ready)
            {
                list.Children.Add(Line("将恢复「"+Engine.Name(plan.UndoMode.Value)+"」",Ink,true));
                if(display!=null) Note(list,"保存后将恢复原显示设置　"+display.Original,false);
                else if(problem!=null) Note(list,"上次显示记录无法读取。撤销后请从首页核对显示设置。",true);
                else Note(list,"保留当前显示设置，不自动开启拉伸。",false);
                Note(list,"只还原上次切换改过的启动设置，包括游戏自启。保留首次备份、极简启动和拉伸偏好。完成后请按首页提示重启。",false);
                foreach(var edit in plan.Edits) ChangeRow(list,edit,true);
            }
            else foreach(var issue in plan.Issues) Note(list,issue,true);
            var review=Sheet("撤销上次切换",ready ?
                "仅限本机和当前账户。系统启动设置影响整台电脑。此记录只能撤销一次。" :
                "当前无法安全撤销，设置保持不变。",list,ready ? "确认撤销" : null);
            review.Owner=owner;
            return review;
        }

        // Showing this window never commits anything. Sheet focuses Cancel, and
        // leaves out the confirmation button if the plan is informational only.
        private Window RegistrationPreview(Window owner, RegistrationPlan plan, bool restore)
        {
            var rows = new StackPanel();
            var source = plan.Source;
            string verb = restore ? "恢复" : "备份";
            bool ready = plan.Count > 0;
            var summary = new StackPanel();
            summary.Children.Add(Line(ready ? "可" + verb + " " + plan.Count + " 项" :
                "没有可" + verb + "的登记",ready ? Accent : Ink,true));
            if (source != null)
            {
                summary.Children.Add(Line(source.Time == default(DateTime) ? "备份目录　" + source.Name :
                    "备份时间　" + source.Time.ToString("yyyy-MM-dd HH:mm:ss"),Muted));
                summary.Children.Add(Line("数据位置　" + source.Root,Muted));
            }
            if (!String.IsNullOrWhiteSpace(plan.Message))
                summary.Children.Add(Line(plan.Message,Ink));
            rows.Children.Add(new Border { Child = summary, Background = ColorOf(ready ? "#ECF9F6" : "#F4F7F9"),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(14,10,14,11) });
            if (restore)
            {
                Note(rows,"游戏无法启动时，请先切回 ACE 模式，按提示重启。仍有问题时，请用游戏官方客户端修复。",false);
                Note(rows,"恢复会影响整台电脑。只补回仍缺失的按需启动登记，跳过现有登记。Windows 会设置权限和登记格式。不会补齐驱动文件或启动任何组件。",ready);
            }
            else
            {
                Note(rows,"只保存已停止、文件缺失、按需启动的带编号 ACE-CORE 和 ACE-GAME 旧登记。不会清理登记、修改启动设置或复制驱动文件。",false);
            }
            if (plan.Lines != null && plan.Lines.Length > 0)
            {
                var title = Line("逐项检查",Ink,true);
                title.Margin = new Thickness(0,14,0,6);
                rows.Children.Add(title);
                foreach (var text in plan.Lines)
                {
                    if (String.IsNullOrWhiteSpace(text)) continue;
                    rows.Children.Add(new Border { Child = Line(text,Ink), Padding = new Thickness(0,8,0,8),
                        BorderBrush = Divider, BorderThickness = new Thickness(0,1,0,0) });
                }
            }
            var dialog = Sheet(verb + "登记预览","仅限创建备份的电脑和 Windows 账户。其他来源的备份只能查看。",rows,
                ready ? "确认" + verb + " " + plan.Count + " 项" : null);
            dialog.Owner = owner;
            dialog.Width = Math.Min(SystemParameters.WorkArea.Width,570);
            return dialog;
        }

        private void BackupRow(StackPanel rows, BackupItem entry, bool distinguishRoots, Func<BackupItem,Task> preview)
        {
            var row = new StackPanel { Margin = new Thickness(2,11,2,12) };
            var heading = new DockPanel();
            var title = Line("",Ink,true);
            var time = Line("",Muted);
            var scope = Line("",Ink);
            var result = Line("",Muted);
            var button = Command("校验",delegate { });
            Button restoreEntry = null;
            if (entry.IsRegistration)
            {
                restoreEntry = Command("一键恢复",delegate { });
                restoreEntry.Margin = new Thickness(8,0,0,0);
                restoreEntry.VerticalAlignment = VerticalAlignment.Center;
                restoreEntry.Click += async delegate {
                    if (restoreEntry.IsEnabled) await preview(entry);
                };
                DockPanel.SetDock(restoreEntry,Dock.Right);
                heading.Children.Add(restoreEntry);
            }
            button.Margin = new Thickness(10,0,0,0);
            button.MinWidth = 76;
            button.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(button,Dock.Right);
            heading.Children.Add(button);
            var label = new StackPanel();
            label.Children.Add(title);
            label.Children.Add(time);
            heading.Children.Add(label);
            row.Children.Add(heading);
            row.Children.Add(scope);
            row.Children.Add(result);
            if (distinguishRoots) row.Children.Add(Line("数据位置　" + entry.Root,Muted));
            Action display = delegate {
                title.Text = entry.Title;
                time.Text = (entry.Time == default(DateTime) ? entry.Name : entry.Time.ToString("yyyy-MM-dd HH:mm"))
                    + "   ·   " + entry.FileCount + " 个文件";
                scope.Text = entry.Scope;
                scope.Visibility = String.IsNullOrEmpty(entry.Scope) ? Visibility.Collapsed : Visibility.Visible;
                result.Text = entry.Description;
                result.Foreground = entry.Warning ? Alert : entry.State == BackupState.Verified ? Accent : Muted;
                button.Content = entry.State == BackupState.Pending ? "校验" : "重新校验";
                button.Visibility = entry.State == BackupState.NoList ? Visibility.Collapsed : Visibility.Visible;
                AutomationProperties.SetName(button,button.Content + " " + title.Text + " " + time.Text);
                if (restoreEntry != null)
                {
                    restoreEntry.IsEnabled = entry.State == BackupState.Pending || entry.State == BackupState.Verified;
                    restoreEntry.ToolTip = restoreEntry.IsEnabled ? "先校验备份并预览，确认后才恢复" : "请先核对备份文件和校验清单";
                    ToolTipService.SetShowOnDisabled(restoreEntry,true);
                    AutomationProperties.SetName(restoreEntry,"一键恢复 " + title.Text + " " + time.Text);
                }
            };
            button.Click += async delegate {
                if (!button.IsEnabled) return;
                button.IsEnabled = false;
                if (restoreEntry != null) restoreEntry.IsEnabled = false;
                result.Text = "正在核对 SHA-256…";
                result.Foreground = Muted;
                try
                {
                    var checkedItem = await Task.Run(() => BackupCatalog.Verify(entry));
                    if (closed || !row.IsLoaded) return;
                    entry = checkedItem;
                    display();
                }
                catch (Exception)
                {
                    if (closed || !row.IsLoaded) return;
                    result.Text = "校验中断，请稍后重试。";
                    result.Foreground = Alert;
                }
                finally { button.IsEnabled = true; }
            };
            display();
            rows.Children.Add(new Border { Child = row, BorderBrush = Divider, BorderThickness = new Thickness(0,1,0,0) });
        }

        private Window BackupCenterWindow()
        {
            var rows = new StackPanel();
            var panel = Sheet("备份中心","登记备份仅可在原电脑、原 Windows 账户下恢复。SHA-256 校验用于核对文件和清单。",rows,null);
            panel.Width = Math.Min(SystemParameters.WorkArea.Width,570);
            var status = Line("",Muted);
            status.Margin = new Thickness(0,0,0,10);
            status.Visibility = Visibility.Collapsed;
            bool writing = false;
            panel.Closing += delegate(object sender,System.ComponentModel.CancelEventArgs e) {
                if (writing) e.Cancel = true;
            };
            Action<string,System.Windows.Media.Brush> report = delegate(string message,System.Windows.Media.Brush brush) {
                status.Text = message;
                status.Foreground = brush;
                status.Visibility = String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
                if (status.Visibility == Visibility.Visible) status.BringIntoView();
            };
            Action refresh = null;
            Func<Task> undo=async delegate {
                if(closed || busy || applying || !panel.IsVisible || !rows.IsEnabled) return;
                rows.IsEnabled=false;
                report("正在核对上次切换与当前设置…",Muted);
                bool recheck=false;
                try
                {
                    var plan=await Task.Run(()=>Engine.UndoPreview(new SystemStore()));
                    if(closed || !panel.IsVisible) return;
                    report("",Muted);
                    bool daily=plan.UndoMode==Mode.Daily;
                    if(daily) RefreshDisplayRecord();
                    var display=daily ? savedDisplay : null;
                    string problem=daily ? displayProblem : null;
                    var dialog=UndoReview(panel,plan,display,problem);
                    if(dialog.ShowDialog()!=true || closed || !panel.IsVisible ||
                        !plan.UndoMode.HasValue || plan.Issues.Count!=0 || plan.Edits.Count==0) return;
                    writing=applying=true;
                    ((FrameworkElement)panel.Content).IsEnabled=false;
                    report("正在撤销上次切换…",Muted);
                    Action recover=display==null ? null : new Action(()=>RecoverDisplay(display));
                    var failure=await Task.Run(()=>RetainedDisplay.Commit(daily,()=>Engine.UndoSwitch(plan),recover));
                    if(closed || !panel.IsVisible) return;
                    if(failure!=null) problem=failure.Message;
                    string result="已恢复「"+Engine.Name(plan.UndoMode.Value)+"」。"+
                        (problem!=null ? "请在首页核对显示设置。" : display==null ? "" : "已恢复原显示设置。");
                    refresh();
                    report(result,problem==null ? Ink : Alert);
                    await RefreshView(result);
                    if(problem!=null && !closed && panel.IsVisible)
                        MessageBox.Show(panel,result+"\n\n"+problem,"请核对显示设置",MessageBoxButton.OK,MessageBoxImage.Warning);
                }
                catch(Exception e)
                {
                    if(!closed && panel.IsVisible)
                    {
                        report(e.Message,Alert);
                        recheck=writing;
                    }
                }
                finally
                {
                    if(writing) writing=applying=false;
                    if(!closed && panel.IsVisible)
                    {
                        ((FrameworkElement)panel.Content).IsEnabled=true;
                        rows.IsEnabled=true;
                    }
                }
                if(recheck && !closed) await RefreshView();
            };
            Func<BackupItem,Task> preview = async delegate(BackupItem item) {
                if (closed || busy || applying || !panel.IsVisible || !rows.IsEnabled) return;
                bool restore = item != null;
                rows.IsEnabled = false;
                report(restore ? "正在核对备份来源、文件和当前登记…" : "正在查找本机可备份的旧登记…",Muted);
                try
                {
                    var plan = await Task.Run(() => RegistrationRecovery.Preview(item));
                    if (closed || !panel.IsVisible) return;
                    report("",Muted);
                    var dialog = RegistrationPreview(panel,plan,restore);
                    if (dialog.ShowDialog() != true || plan.Count <= 0 || closed || !panel.IsVisible) return;
                    // Prevent a close only during commit. A dismissed preview
                    // never enters this section, even if the scan completed late.
                    writing = applying = true;
                    ((FrameworkElement)panel.Content).IsEnabled = false;
                    report(restore ? "正在复核并恢复登记，请稍候…" : "正在保存登记备份，请稍候…",Muted);
                    string result = await Task.Run(() => RegistrationRecovery.Apply(plan));
                    if (closed || !panel.IsVisible) return;
                    refresh();
                    report(result,plan.HadErrors ? Alert : Ink);
                    if (restore)
                    {
                        await RefreshView(plan.HadErrors ? null : result);
                        if (plan.HadErrors && !closed) SetMessage("部分登记未能恢复或核实，请在备份中心查看结果。",true);
                    }
                }
                catch (Exception error)
                {
                    if (!closed && panel.IsVisible) report(error.Message,Alert);
                }
                finally
                {
                    if (writing) writing = applying = false;
                    if (!closed && panel.IsVisible)
                    {
                        ((FrameworkElement)panel.Content).IsEnabled = true;
                        rows.IsEnabled = true;
                    }
                }
            };
            refresh = delegate {
                rows.Children.Clear();
                OriginalBackupCard(rows);
                LastSwitchCard(rows,undo);
                var roots = new List<string>();
                bool installed = false;
                try
                {
                    if (InstallLocation.IsInstalled)
                    {
                        roots.Add(InstallLocation.SharedDataFolder);
                        roots.Add(InstallLocation.DataFolder);
                        installed = true;
                    }
                }
                catch (Exception) { Note(rows,"无法读取部分数据位置，请检查安装。",true); }
                var catalog = BackupCatalog.Read(roots.ToArray());
                var heading = new DockPanel { Margin = new Thickness(0,12,0,8) };
                var button = Command("刷新",delegate { report("",Muted); refresh(); });
                button.Margin = new Thickness(8,0,0,0);
                DockPanel.SetDock(button,Dock.Right);
                heading.Children.Add(button);
                var save = Command("备份登记",delegate { });
                save.IsEnabled = installed;
                save.ToolTip = installed ? "查看本机可备份的旧登记，不清理任何项目" : "请从已安装的程序打开，并确认数据位置可用";
                ToolTipService.SetShowOnDisabled(save,true);
                save.Click += async delegate { if (save.IsEnabled) await preview(null); };
                DockPanel.SetDock(save,Dock.Right);
                heading.Children.Add(save);
                var caption = Line("历史备份  ·  " + catalog.Items.Count + " 份",Ink,true);
                caption.VerticalAlignment = VerticalAlignment.Center;
                heading.Children.Add(caption);
                rows.Children.Add(heading);
                rows.Children.Add(status);
                foreach (var warning in catalog.Warnings) Note(rows,warning,true);
                if (catalog.Items.Count == 0 && catalog.Warnings.Count == 0)
                    Note(rows,installed ? "还没有历史备份。可点「备份登记」预览本机可保存的旧登记。" :
                        "请从已安装的程序打开备份中心并确认数据位置可用。",false);
                bool separate = roots.Count == 2 && !String.Equals(roots[0],roots[1],StringComparison.OrdinalIgnoreCase);
                foreach (var entry in catalog.Items) BackupRow(rows,entry,separate,preview);
            };
            refresh();
            return panel;
        }
    }
}
