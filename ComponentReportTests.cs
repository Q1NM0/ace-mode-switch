using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.ServiceProcess;
using Inventory = LocalAceSwitch.ComponentReport.Inventory;

namespace LocalAceSwitch
{
    // Synthetic observations only. Never touch live processes or the service manager.
    internal static class ComponentReportTests
    {
        private static void Check(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }

        private static void Expect(Inventory items,bool busy,bool unknown,bool canPause)
        {
            var report = items.Report();
            Check(report.Busy == busy && report.Unknown == unknown && report.CanPause == canPause &&
                report.Warning == (busy || unknown),report.Summary + " / " + report.Detail);
            string text = report.Summary + report.Detail;
            Check(!text.Contains("Private") && !text.Contains(@":\") && !text.Contains(".exe") &&
                text.Contains("已识别"),"Report exposes identifiers or overstates coverage");
        }

        private static void Coverage()
        {
            var data = new Inventory();
            var plan = new Plan(new SystemStore()) { MissingFiles = new[] { "ACE-CORE123" } };
            PausePlan.DescribeCoverage(plan,data.Report());
            Check(plan.CoverageWarning && plan.MissingNotice == null,"Missing observation must not count as stopped");
            data.Service("ace-core123",true,ServiceControllerStatus.Stopped);
            var snapshot = data.Report();
            PausePlan.DescribeCoverage(plan,snapshot);
            Check(!plan.CoverageWarning && plan.InactiveMissing.Length == 1 && plan.WarningDetail == "",
                "Inactive missing registration did not produce a neutral notice");
            plan.Unverified = new[] { "ACE-CORE234" };
            PausePlan.DescribeCoverage(plan,snapshot);
            Check(plan.CoverageWarning && plan.InactiveMissing.Length == 1 &&
                plan.WarningDetail.Contains("ACE-CORE234") && !plan.WarningDetail.Contains("ACE-CORE123"),
                "Mixed registration severity");
            plan.Unverified = new string[0];
            foreach (var status in new ServiceControllerStatus?[] { null, ServiceControllerStatus.Running,
                ServiceControllerStatus.StopPending, ServiceControllerStatus.Paused,ServiceControllerStatus.StartPending })
            {
                var next = new Inventory();
                next.Service("ACE-CORE123",true,status);
                next.Service("ACE-CORE234",true,ServiceControllerStatus.Stopped);
                PausePlan.DescribeCoverage(plan,next.Report());
                Check(plan.CoverageWarning && plan.InactiveMissing.Length == 0 &&
                    plan.WarningDetail.Contains("ACE-CORE123"),"Active or unknown missing registration was muted");
            }
            data.Service("ACE-CORE123",true,ServiceControllerStatus.Running);
            Check(!data.Report().ConfirmedStopped("ace-core123") && snapshot.ConfirmedStopped("ACE-CORE123"),
                "Contradictory or stale samples");
            plan.MissingFiles = new string[0];
            PausePlan.DescribeCoverage(plan,data.Report());
            Check(!plan.CoverageWarning && plan.InactiveMissing.Length == 0 && plan.WarningDetail == "",
                "Stale warnings");
            Check(!PausePlan.ConfirmedMissing(null) && !PausePlan.ConfirmedMissing("invalid\0name") &&
                !PausePlan.ConfirmedMissing(typeof(Inventory).Assembly.Location) &&
                PausePlan.ConfirmedMissing(System.IO.Path.Combine(System.IO.Path.GetTempPath(),Guid.NewGuid().ToString("N"))),
                "File lookup failures must not be treated as proof of absence");
            Console.WriteLine("PASS missing/stopped, unknown, running, transitional, mixed and stale observations");
        }

        private static void ResidueEvidence()
        {
            const string name = "ace-game-0", image = @"\SystemRoot\System32\drivers\ace-game-0.sys";
            string drivers = Environment.SystemDirectory + @"\drivers\";
            string vendor = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\AntiCheatExpert\";
            var absent = new Win32Exception(1060);
            var wrapped = new InvalidOperationException("SCM",absent);
            Func<string,bool> missing = file => String.Equals(file,drivers + name + ".sys",StringComparison.OrdinalIgnoreCase);
            Func<HashSet<string>> loaded = () => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ntoskrnl.exe", "other.sys" };
            Check(DriverResidue.Check(name,1,3,image,wrapped,missing,loaded),"Missing numbered game driver");
            Check(DriverResidue.Check("ACE-CORE10405",1,3,@"\??\" + vendor + "ACE-CORE10405.sys",absent,
                file=>file==vendor+"ACE-CORE10405.sys",loaded),"Missing numbered vendor driver");
            foreach (string id in new[] {"ACE-CORE1","ACE-CORE12345678","ACE-GAME-123"})
                Check(DriverResidue.Check(id,1,3,drivers+id+".sys",absent,file=>true,loaded),"Supported number length " + id);
            foreach (string id in new[] {"ACE-BOOT","ACE-GAME","ACE-CORE","ACE-CORE123456789","ACE-GAME-1234",
                "ACE-GAME-1x","ACE-CORE-1","ACE-GAME-０","ACE-Other","AntiCheatExpert Service"})
                Check(!DriverResidue.Check(id,1,3,drivers+id+".sys",absent,file=>true,loaded),"Unexpected family " + id);
            foreach (string file in new[] { null, "", @"D:\Other\ace-game-0.sys", drivers+"ace-game-1.sys",
                drivers+@"sub\..\ace-game-0.sys", @"\??\"+image, image+" -autorun", image+":extra", vendor+"ace-game-0.exe" })
                Check(!DriverResidue.Check(name,1,3,file,absent,p=>true,loaded),"Untrusted driver path");
            foreach (int start in new[] {-1,0,1,2,4,5})
                Check(!DriverResidue.Check(name,1,start,image,absent,missing,loaded),"Unexpected startup value");
            foreach (int type in new[] {-1,0,2,16,17,272})
                Check(!DriverResidue.Check(name,type,3,image,absent,missing,loaded),"Unexpected service type");
            foreach (Exception error in new Exception[] {null,new Win32Exception(5),new Win32Exception(1072),
                new InvalidOperationException("SCM",new Win32Exception(5)),new InvalidOperationException("1060")})
                Check(!DriverResidue.Check(name,1,3,image,error,missing,loaded),"SCM absence not established");
            Check(!DriverResidue.Check(name,1,3,image,absent,p=>false,loaded) &&
                !DriverResidue.Check(name,1,3,image,absent,p=>{throw new UnauthorizedAccessException();},loaded),
                "Present or unreadable file mistaken for missing");
            Check(!DriverResidue.Check(name,1,3,image,absent,missing,()=>null) &&
                !DriverResidue.Check(name,1,3,image,absent,missing,()=>new HashSet<string>()) &&
                !DriverResidue.Check(name,1,3,image,absent,missing,()=>{throw new Win32Exception(5);}),
                "Unavailable driver list mistaken for proof of absence");
            var active = loaded();
            active.Add("ACE-GAME-0.SYS");
            Check(!DriverResidue.Check(name,1,3,image,absent,missing,()=>active),"Loaded driver classified as residue");
            Check(!DriverResidue.MissingInPlace(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"),name+".sys")),
                "Missing parent cannot prove a stale registration");
            var incomplete = new Inventory { DriverListIncomplete = true };
            Expect(incomplete,false,true,false);
            Console.WriteLine("PASS residue evidence, SCM errors, strict names, paths, startup values, missing files and loaded drivers");
        }

        private static void ResidueCoverage()
        {
            var data = new Inventory();
            data.Residue("ace-game-0");
            Expect(data,false,false,true);
            var snapshot = data.Report();
            Check(snapshot.ConfirmedResidue("ACE-GAME-0") && !snapshot.ConfirmedStopped("ACE-GAME-0") &&
                !snapshot.ConfirmedResidue("ACE-GAME-1"),"Residue classification must be specific to one name");
            var plan = new Plan(new SystemStore()) { MissingFiles = new[] { "ACE-GAME-0" } };
            PausePlan.DescribeCoverage(plan,snapshot);
            Check(!plan.CoverageWarning && plan.ResidualMissing.Length == 1 && plan.InactiveMissing.Length == 0 &&
                !String.IsNullOrEmpty(plan.MissingNotice),"Residue needs its own neutral notice");
            Engine.CheckIdle(plan,snapshot);
            Check(plan.Issues.Count == 0,"A verified leftover blocked the requested mode");
            var changed = new Plan(new SystemStore());
            Engine.CheckIdle(changed,snapshot);
            Check(changed.Issues.Count != 0,"Unexpected residue during preview must require a new inspection");
            var after = new Plan(new SystemStore()) { MissingFiles = new[] { "ACE-GAME-0" } };
            PausePlan.DescribeCoverage(after,snapshot);
            Check(plan.Matches(after),"Stable preview failed");
            var stopped = new Inventory();
            stopped.Service("ACE-GAME-0",true,ServiceControllerStatus.Stopped);
            PausePlan.DescribeCoverage(after,stopped.Report());
            Check(!plan.Matches(after),"Service reappeared after preview");
            PausePlan.DescribeCoverage(after,snapshot);
            after.MissingFiles = new string[0];
            Check(!plan.Matches(after),"File reappeared after preview");

            // One uninstalled driver and three stopped registrations, with only boot and tray active.
            data.Service("ACE-BOOT",true,ServiceControllerStatus.Running);
            data.Process("ACE-Tray.exe",null);
            plan.MissingFiles = new[] {"ACE-GAME-0","ACE-CORE10405","ACE-CORE20405","ACE-CORE30405"};
            for (int i=1;i<plan.MissingFiles.Length;i++)
                data.Service(plan.MissingFiles[i],true,ServiceControllerStatus.Stopped);
            Expect(data,true,false,true);
            PausePlan.DescribeCoverage(plan,data.Report());
            Check(!plan.CoverageWarning && plan.ResidualMissing.Length==1 && plan.InactiveMissing.Length==3,
                "Mixed stopped and uninstalled registrations blocked the preview");
            plan.Unverified = new[] { "ACE-CORE567" };
            PausePlan.DescribeCoverage(plan,data.Report());
            Check(plan.CoverageWarning && plan.WarningDetail.Contains("ACE-CORE567") &&
                !plan.WarningDetail.Contains("ACE-GAME-0") && plan.ResidualMissing.Length==1,
                "Residue masked a separate registration warning");
            data.Game(new GameInfo { Root = @"D:\Private\Game" });
            data.Process("Game.exe",@"D:\Private\Game\Game.exe");
            Expect(data,true,false,false);
            var unknown = new Inventory();
            unknown.Residue("ACE-GAME-0");
            unknown.Service("ACE-CORE123",true,null);
            Expect(unknown,false,true,false);

            plan.Unverified = new string[0];
            plan.MissingFiles = new[] { "ACE-GAME-0" };
            foreach (bool residueFirst in new[] {true,false})
            foreach (var status in new ServiceControllerStatus?[] {null,ServiceControllerStatus.Running,ServiceControllerStatus.StartPending})
            {
                var conflict = new Inventory();
                if (residueFirst) conflict.Residue("ace-game-0");
                conflict.Service("ACE-GAME-0",true,status);
                if (!residueFirst) conflict.Residue("ace-game-0");
                var report = conflict.Report();
                PausePlan.DescribeCoverage(plan,report);
                Check(!report.CanPause && !report.ConfirmedResidue("ace-game-0") && plan.CoverageWarning &&
                    plan.ResidualMissing.Length==0 && plan.MissingNotice==null,"Conflicting status was muted");
            }
            PausePlan.DescribeCoverage(plan,snapshot);
            PausePlan.DescribeCoverage(plan,null);
            Check(plan.CoverageWarning && plan.ResidualMissing.Length==0 && plan.MissingNotice==null,
                "Residue from previous inspection leaked into a later preview");
            Console.WriteLine("PASS separate residue notice, mixed severity, actual activity, unknown and conflicting observations");
        }

        private static void Discovery()
        {
            var data = new Inventory();
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) + @"\AntiCheatExpert\";
            string driver = root + @"New\Vendor.sys";
            string program = root + @"New\New service.exe";
            Func<string,bool> found = file => file == driver || file == program;
            foreach (string name in new[] { "ACE-BOOT", "ACE-ADVT", "ACE-CORE12345", "ACE-GAME",
                "ace-game-0", "ACE-SSC-DRV64", "AntiCheatExpert Service", "AntiCheatExpert Protection" })
                data.Discover(name,driver,found);
            Check(String.IsNullOrEmpty(data.Report().Discovery),"Known registrations flagged as new");
            foreach (string path in new[] { null, "", @"C:\Tools\svc.exe " + driver,
                "\"C:\\Tools\\svc.exe\" \"" + program + "\"", @"D:\Other\AntiCheatExpert\driver.sys",
                root.TrimEnd('\\') + @"-other\driver.sys", root + @"sub\..\Vendor.sys",
                root + @"..\Other\Vendor.sys", root + @"..\AntiCheatExpert\New\Vendor.sys",
                root + @"sub\.\Vendor.sys", root + "a.exe:b.exe", root + @"dir/thing.exe",
                "\"" + program, "\"" + program + "\"tail", root + "note.txt",
                root + @"%USERPROFILE%\test.exe", root + "bad\0name.exe", root + @"cmd.bat --copy svc.exe" })
                data.Discover("OtherACE-Name",path,file => true);
            data.Discover("OtherName",driver,file=>false);
            Check(String.IsNullOrEmpty(data.Report().Discovery),"Mistook arguments, traversal, missing or unrelated file for a new registration");
            data.Discover("ACE-Unknown",null,found);
            data.Discover("ace-unknown",null,found);
            data.Discover("AntiCheatExpertNext",null,found);
            data.Discover("NewVendor",@"\??\" + driver,found);
            data.Discover("AnotherName","\"" + program + "\" --run",found);
            data.Discover("OtherVendor",@"%ProgramFiles%\AntiCheatExpert\New\Vendor.sys",found);
            var report = data.Report();
            Expect(data,false,false,true);
            Check(!report.GameActive && !report.ConfirmedStopped("ACE-Unknown") &&
                report.Discovery.Contains("5 项") && report.Discovery.Contains("ACE-Unknown") &&
                report.Discovery.Contains("AntiCheatExpertNext") && report.Discovery.Contains("AnotherName") &&
                report.Discovery.Contains("NewVendor") && report.Discovery.Contains("OtherVendor") &&
                !report.Discovery.Contains(@":\") && !report.Discovery.Contains(".sys") &&
                !report.Discovery.Contains(".exe"),"New registrations not reported separately");
            data.Discover(@"ACE-X C:\Personal\secret.exe",null,found);
            for (int i=0;i<100;i++) data.Discover("ACE-Test-" + i,null,found);
            Check(data.Report().Discovery.Length < 800 && data.Report().Discovery.Contains("106 项") &&
                !data.Report().Discovery.Contains("secret"),"Long list or unsafe service name in discovery");
            data.Service("ACE-BOOT",true,ServiceControllerStatus.Running);
            data.Game(new GameInfo { Root = @"D:\Test", Launcher = @"D:\Test\Launcher.exe" });
            data.Process("Launcher.exe",@"D:\Test\Launcher.exe");
            Expect(data,true,false,false);
            Check(data.Report().GameActive,"Game status lost after discovery");
            Console.WriteLine("PASS independent service discovery, known families, path boundaries, bounded private output");
        }

        private static void OnlineHints()
        {
            var before = DiscoveryRules.Active;
            try
            {
                DiscoveryRules.Publish(new DiscoveryRules(1,new[] {"ExactOne"},new string[0],new string[0]));
                var scan = new Inventory();
                DiscoveryRules.Publish(new DiscoveryRules(2,new[] {"ExactTwo"},new string[0],new string[0]));
                var newer = new Inventory();
                foreach (var name in new[] {"ExactOne","ExactTwo"})
                {
                    scan.Discover(name,null,file=>false);
                    newer.Discover(name,null,file=>false);
                }
                Check(scan.Report().Discovery.Contains("ExactOne") && !scan.Report().Discovery.Contains("ExactTwo") &&
                    newer.Report().Discovery.Contains("ExactTwo") && !newer.Report().Discovery.Contains("ExactOne"),
                    "A single scan used mixed active revisions");
            }
            finally { DiscoveryRules.Publish(before); }
            var rules = new DiscoveryRules(2,new[] {"ExampleService","ACE-BOOT"},
                new[] {"ExampleDriver-"},new[] {@"Example\Game Tools",@"Vendor\Plugin"});
            var data = new Inventory(rules);
            var original = data.Report();
            // Changing the provider's backing arrays cannot change the current scan.
            rules.Names[0] = "ChangedName";
            rules.Prefixes[0] = "ChangedPrefix-";
            rules.Folders[0] = @"Changed\Location";
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string other = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string image = root + @"\Example\Game Tools\Nested\Worker.exe";
            string driver = root + @"\Vendor\Plugin\Driver.sys";
            Func<string,bool> rejectRead = delegate { throw new InvalidOperationException("Unexpected file lookup"); };
            foreach (var name in new[] {"exampleServiceX","OtherExampleDriver-2","ChangedName",
                "ChangedPrefix-1","ACE-BOOT","AntiCheatExpert Service"})
                data.Discover(name,null,rejectRead);
            foreach (var remainder in new[] {@"Changed\Location\Worker.exe",@"Vendor\PluginExtra\Worker.exe",
                @"Other\Vendor\Plugin\Worker.exe",@"Vendor\Plugin\..\Driver.sys",@"Vendor\Plugin\..\Plugin\Driver.sys",
                @"Vendor\Plugin\.\Driver.sys",@"Vendor\Plugin\BAD.\Driver.sys",@"Vendor\Plugin\\Driver.sys",
                @"Vendor\Plugin\Driver.sys::x.sys",@"Vendor\Plugin\NUL.sys",@"Vendor\Plugin\%TMP%\file.sys",
                @"Vendor\Plugin\logs.txt",@"Vendor\Plugin\file/other.sys",@"Vendor\Plugin\unquoted file.exe",
                @"Vendor\Plugin\bad\..\..\..\Driver.sys"})
                data.Discover("Invalid",root + "\\" + remainder,rejectRead);
            foreach (string invalid in new[] {image,@"\\remote\Vendor\Plugin\Worker.exe",
                "\""+driver+"\"extra","\""+image,"\"C:\\Other\\runner.exe\" \""+image+"\"",
                @"C:\Other\runner.exe " + driver, @"%SystemDrive%\Program Files\Vendor\Plugin\Driver.sys"})
                data.Discover("NotMatched",invalid,rejectRead);
            data.Discover("Unavailable",driver,file => false);
            data.Discover("Directory",driver,file=>ComponentReport.NonRedirected(file,p=>FileAttributes.Directory));
            data.Discover("FileLink",driver,file=>ComponentReport.NonRedirected(file,
                p=>p==driver ? FileAttributes.ReparsePoint : FileAttributes.Directory));
            data.Discover("DirectoryLink",driver,file=>ComponentReport.NonRedirected(file,delegate(string p) {
                Check(!p.Contains("Plugin"),"Inspected a redirected child");
                return p.EndsWith("Vendor",StringComparison.OrdinalIgnoreCase) ?
                    FileAttributes.Directory | FileAttributes.ReparsePoint : FileAttributes.Directory;
            }));
            Check(data.Report().Discovery=="","Unrelated, redirected or ambiguous command became a hint");
            data.Discover("EXAMPLESERVICE",null,rejectRead);
            data.Discover("exampleservice",driver,rejectRead);
            data.Discover("eXampleDriver-2",null,rejectRead);
            data.Discover("Tool","\"" + image + "\" /switch",p=>p==image);
            data.Discover("Tool",driver,p=>true);
            data.Discover("SignedFolder",@"\??\"+driver,p=>ComponentReport.NonRedirected(p,
                q=>q==driver ? FileAttributes.Normal : FileAttributes.Directory));
            data.Discover("AlternateRoot",@"%ProgramFiles(x86)%\Vendor\Plugin\Driver.sys",
                p=>p==other+@"\Vendor\Plugin\Driver.sys");
            data.Discover("CaseFold",@"%ProgramW6432%\vendor\PLUGIN\Driver.sys",
                p=>String.Equals(driver,p,StringComparison.OrdinalIgnoreCase));
            var after = data.Report();
            Check(after.Discovery.Contains("6 项") && after.Discovery.Contains("EXAMPLESERVICE") &&
                after.Discovery.Contains("eXampleDriver-2") && after.Discovery.Contains("Tool") &&
                after.Discovery.Contains("SignedFolder") && after.Discovery.Contains("AlternateRoot") &&
                after.Discovery.Contains("CaseFold") && !after.Discovery.Contains(".sys") &&
                !after.Discovery.Contains("Worker") && !after.Discovery.Contains(@":\"),"New detection rules missed or exposed data");
            Check(!ComponentReport.Related("EXAMPLESERVICE",driver) && !ComponentReport.Related("ExampleDriver-2",driver) &&
                !after.ConfirmedStopped("EXAMPLESERVICE") && !after.GameActive && original.Detail==after.Detail &&
                original.Summary==after.Summary,"New rules leaked into component activity");
            Expect(data,false,false,true);
            data.Discover("ACE-Unknown",null,rejectRead);
            data.Discover("Fallback",root+@"\AntiCheatExpert\Test.sys",p=>true);
            Check(data.Report().Discovery.Contains("8 项"),"A new rule suppressed built-in detection");
            var next = new Inventory(rules);
            next.Discover("EXAMPLESERVICE",null,rejectRead);
            next.Discover("ExampleDriver-2",null,rejectRead);
            next.Discover("Tool","\""+image+"\"",rejectRead);
            Check(next.Report().Discovery=="","Stale rules used by next scan");
            next.Discover("ChangedName",null,rejectRead);
            Check(next.Report().Discovery.Contains("ChangedName"),"Fresh scan missed the updated rules");
            Console.WriteLine("PASS signed discovery hints, per-scan snapshot, path safety, redirect and activity isolation");
        }

        private static void LoginPermissions()
        {
            var inventory=new Inventory();
            inventory.Service("ACE-BOOT",true,ServiceControllerStatus.Stopped);
            inventory.UnreadableStatus("AntiCheatExpert Protection",false,272,4,
                new InvalidOperationException("service",new Win32Exception(5)));
            var report=inventory.Report();
            var check=StartupAudit.DailyCheck(report,4,true,"已停止",false);
            Check(check.Message==null && check.History.Contains("权限不足") &&
                !check.History.Contains("核对通过"),"A denied status should be logged, not shown or called a pass");
            Check(report.Unknown && report.ServiceAccessDenied && report.Warning && !report.CanPause &&
                !report.ConfirmedStopped("AntiCheatExpert Protection"),"Interactive diagnostics lost an unknown service");
            Check(!check.Complete && StartupAudit.DailyCheck(report,4,false,"已停止",false).Message!=null &&
                StartupAudit.DailyCheck(report,3,true,"已停止",false).Message!=null &&
                StartupAudit.DailyCheck(report,1,true,"已停止",false).Message!=null &&
                StartupAudit.DailyCheck(report,4,true,"运行中",false).Message!=null &&
                StartupAudit.DailyCheck(report,4,true,"未知",false).Message!=null &&
                StartupAudit.DailyCheck(report,4,true,"已停止",true).Message!=null,
                "A denied status hid an independent startup problem");
            int samples=0,waits=0;
            var result=StartupAudit.CheckUntilSettled(()=>{samples++;return check;},()=>waits++);
            Check(result==check && samples==1 && waits==0,"Permission-only login should finish after one observation");
            var pending=StartupAudit.DailyCheck(report,4,true,"运行中",false);
            samples=waits=0;
            result=StartupAudit.CheckUntilSettled(()=>{samples++;return pending;},()=>waits++);
            Check(result.Message!=null && samples==13 && waits==12,"Real warnings still need bounded retries");
            samples=waits=0;
            result=StartupAudit.CheckUntilSettled(()=>++samples==1 ? pending : null,()=>waits++);
            Check(result==null && samples==2 && waits==1,"Superseded login check was not cancelled");
            Console.WriteLine("PASS permission-only exit, real anomaly retries and replaced check cancellation");
            inventory.UnreadableStatus("AntiCheatExpert Service",false,16,4,new UnauthorizedAccessException());
            Check(StartupAudit.DailyCheck(inventory.Report(),4,true,"已停止",false).Message==null,
                "Two disabled services should follow the same rule");
            foreach(var add in new Action<Inventory>[] {
                i=>i.Service("ACE-BOOT",true,null), i=>i.Service("ACE-GAME",true,ServiceControllerStatus.StartPending),
                i=>i.Service("Other",false,null), i=>i.Service("Other",false,ServiceControllerStatus.Running),
                i=>i.UnreadableStatus("Other",false,16,4,new Win32Exception(1060)),
                i=>i.UnreadableStatus("Other",false,16,3,new Win32Exception(5)),
                i=>i.UnreadableStatus("Other",false,null,4,new Win32Exception(5)),
                i=>i.UnreadableStatus("Other",false,16,null,new Win32Exception(5)),
                i=>i.UnreadableStatus("ACE-GAME",true,1,4,new Win32Exception(5)),
                i=>i.RegistrationUnknown=true, i=>i.ProcessUnknown=true, i=>i.GameUnknown=true,
                i=>i.DriverListIncomplete=true, i=>i.Process("ACE-Tray.exe",null),
                i=>i.Residue("AntiCheatExpert Protection")
            })
            foreach(bool first in new[]{false,true})
            {
                var mixed=new Inventory();
                if(first) add(mixed);
                mixed.UnreadableStatus("AntiCheatExpert Protection",false,272,4,new Win32Exception(5));
                if(!first) add(mixed);
                var issue=StartupAudit.DailyCheck(mixed.Report(),4,true,"已停止",false);
                Check(issue.Message!=null && !issue.Complete && issue.History.Contains("需检查"),
                    "Mixed warning silenced: "+mixed.Report().Detail);
            }
            var clean=StartupAudit.DailyCheck(new Inventory().Report(),4,true,"已停止",false);
            Check(clean.Complete && clean.Message==null && clean.History.Contains("核对通过"),"Passing audit changed");
            Console.WriteLine("PASS login-only permission notice, diagnostics unchanged, 30 mixed cases and startup checks");
        }

        private static int Main()
        {
            LoginPermissions();
            Coverage();
            ResidueEvidence();
            ResidueCoverage();
            Discovery();
            OnlineHints();
            Check(ComponentReport.Related("ACE-BOOT",null) && ComponentReport.Related("ace-game-0",null) &&
                ComponentReport.Related("ACE-CORE12345",null) && ComponentReport.Related("AntiCheatExpert Service",null) &&
                ComponentReport.Related("ACE-Private",@"D:\AntiCheatExpert\Private.exe") &&
                !ComponentReport.Related("ACE-Private",@"D:\Other\Private.exe") &&
                !ComponentReport.Related("DatabaseACE",null),"Service registration matching");
            var items = new Inventory();
            Expect(items,false,false,true);
            items.Service("ACE-BOOT",true,ServiceControllerStatus.Stopped);
            items.Service("ACE-CORE123",true,ServiceControllerStatus.Stopped);
            items.Service("AntiCheatExpert Service",false,ServiceControllerStatus.Stopped);
            Expect(items,false,false,true);
            Check(items.Report().Detail.Contains("已停止"),"Stopped registrations");

            items = new Inventory();
            items.Process("ace-tray.EXE",null);
            Expect(items,true,false,true);
            items.Service("ACE-BOOT",true,ServiceControllerStatus.Running);
            Expect(items,true,false,true);
            items.Service("ACE-Private",true,ServiceControllerStatus.StartPending);
            Expect(items,true,false,false);
            items.Service("Private",true,null);
            Expect(items,true,true,false);
            items = new Inventory();
            items.Service("ACE-BOOT",true,ServiceControllerStatus.StopPending);
            Expect(items,true,false,false);
            items = new Inventory();
            items.Service("ACE-BOOT",false,ServiceControllerStatus.Running);
            Expect(items,true,true,false);
            foreach (var status in new[] { ServiceControllerStatus.Running, ServiceControllerStatus.Paused,
                ServiceControllerStatus.ContinuePending, ServiceControllerStatus.StopPending })
            {
                items = new Inventory();
                items.Service("AntiCheatExpert Protection",false,status);
                Expect(items,true,false,false);
            }
            foreach (var name in new[] { "ACE-Service64.exe", "SGuardSvc64.exe", "ACE-Setup32.exe" })
            {
                items = new Inventory();
                items.Process(name,null);
                Expect(items,true,false,false);
            }

            var title = new GameInfo { Root = @"D:\Private\Game", Name = "Private", Launcher = @"D:\Private\Client\GameLauncher.exe" };
            items = new Inventory();
            items.Game(title);
            items.Process("Private.exe",@"D:\Private\Game-B\Private.exe");
            items.Process("GameLauncher.exe",@"D:\Other\GameLauncher.exe");
            items.Process("Steam.exe",@"C:\Private\Steam.exe");
            items.Process("explorer.exe",null);
            Expect(items,false,false,true);
            items.Process("Private.exe",@"d:\PRIVATE\GAME\Bin\Private.exe");
            Expect(items,true,false,false);
            items = new Inventory();
            items.Game(title);
            items.Process("GameLauncher.exe",title.Launcher);
            Expect(items,true,false,false);
            items = new Inventory();
            items.Game(title);
            items.Process("GameLauncher.exe",null);
            Expect(items,false,true,false);
            items = new Inventory();
            items.Game(title);
            items.Candidate(@"D:\Private\Game\Private.exe");
            items.Process("Private.exe",@"D:\Unrelated\Private.exe");
            Expect(items,false,false,true);
            items.Process("Private.exe",null);
            Expect(items,false,true,false);
            items = new Inventory();
            items.Service("Private",true,null);
            Expect(items,false,true,false);
            Expect(new Inventory { RegistrationUnknown = true },false,true,false);
            Expect(new Inventory { ProcessUnknown = true },false,true,false);
            Expect(new Inventory { GameUnknown = true },false,true,false);
            Console.WriteLine("PASS component inventory, activity, uncertainty and privacy");
            return 0;
        }
    }
}
