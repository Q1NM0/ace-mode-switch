using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using LocalMode=LocalAceSwitch.ScreenMode.Mode;

namespace LocalAceSwitch
{
    // Exercise persistence and fresh-process read-back without opening a monitor,
    // using the installed account, invoking the application, or changing its data.
    internal static class DisplayRecordTests
    {
        private const string Sid="S-1-5-21-101-102-103-2001";
        private const string Id=@"DISPLAY\ACM1111\5&666&0&UID1";
        private const string Link=@"\\?\DISPLAY#ACM1111#5&666&0&UID1#{e6f07b5f-ee97-4a90-b076-33f57bf4eaa7}";

        private static DisplayRecord Sample()
        {
            return new DisplayRecord {
                Monitor=Id, Link=Link, Scale=3, Enable=true, Persistent=true,
                Original=new LocalMode { Size=220, X=2560, Y=1440, Hz=360, Bits=32 },
                Target=new LocalMode { Size=220, X=1568, Y=1080, Hz=240, Bits=32 }
            };
        }
        private static void Require(bool ok, string detail)
        {
            if(!ok) throw new Exception("Display record: "+detail);
        }
        private static void Verify(DisplayRecord saved)
        {
            var expected=Sample();
            Require(saved!=null && saved.Monitor==Id && saved.Link==Link && saved.Enable && saved.Persistent && saved.Scale==3 &&
                saved.Original.Matches(expected.Original) && saved.Target.Matches(expected.Target),"restored values");
        }
        private static void Blocked(Action action,string why)
        {
            try { action(); }
            catch(InvalidDataException) { return; }
            catch(IOException) { return; }
            catch(CryptographicException) { return; }
            throw new Exception("Unexpected success: "+why);
        }
        private static void InvalidValues(DisplayRecord.Storage store)
        {
            foreach(var change in new Action<DisplayRecord>[] {
                r=>r.Monitor=@"ROOT\OTHER\1", r=>r.Link=Link.Replace("UID1","UID2"),
                r=>r.Link=new string('x',129), r=>r.Scale=4,
                r=>r.Scheme="a\nb",r=>r.Scheme=new string('x',65),
                r=>r.Original.Hz=1, r=>r.Target.Hz=500, r=>r.Target.X=0, r=>r.Target.Y=UInt32.MaxValue,
                r=>r.Original.Orientation=1, r=>r.Original.Flags=2
            })
            {
                var record=Sample();
                change(record);
                Blocked(()=>store.Save(record),"invalid display settings");
                Require(store.Read()==null,"invalid values persisted");
            }
        }
        private static void Integrity(DisplayRecord.Storage store,string folder,string root)
        {
            string path=Path.Combine(folder,DisplayRecord.FileName);
            var custom=Sample();
            custom.Target.X=1440;
            custom.Scheme="星河";
            store.Save(custom);
            Require(store.Read().Scheme=="星河" && custom.Matches(store.Read()),"scheme title");
            store.Delete(custom);
            custom.Scheme=null;
            store.Save(custom);
            Require(custom.Matches(store.Read()),"custom mode restore point");
            store.Delete(custom);
            var first=Sample();
            store.Save(first);
            byte[] original=File.ReadAllBytes(path);
            Blocked(()=>store.Save(first),"overwrite original");
            Blocked(store.ForgetInvalid,"forget healthy data");
            Require(first.Matches(store.Read()),"same save changed");
            var changed=store.Read();
            changed.Enable=false;
            Blocked(()=>store.Delete(changed),"changed record");
            changed=store.Read();
            changed.Persistent=false;
            Require(!first.Matches(changed),"wrong persistence accepted");
            Blocked(()=>store.Delete(changed),"persistence changed before delete");
            Require(original.SequenceEqual(File.ReadAllBytes(path)),"existing record modified");
            store.Delete(first);
            store.Save(Sample());
            Require(!first.Matches(store.Read()),"generation reused");
            Blocked(()=>store.Delete(first),"stale record with identical display settings");
            Verify(store.Read());
            store.Delete(store.Read());

            const string other="S-1-5-21-101-102-103-2022";
            var otherFolder=Directory.CreateDirectory(Path.Combine(root,other)).FullName;
            string copy=Path.Combine(otherFolder,DisplayRecord.FileName);
            try
            {
                File.WriteAllBytes(copy,original);
                var wrong=new DisplayRecord.Storage(root,other,BackupCatalog.CheckPath);
                Blocked(()=>wrong.Read(),"different account");
                Blocked(wrong.ForgetInvalid,"foreign data");
            }
            finally { File.Delete(copy); Directory.Delete(otherFolder); }
            foreach(var bytes in new[]{new byte[0],new byte[8193],new byte[original.Length]})
            {
                File.WriteAllBytes(path,bytes);
                Blocked(()=>store.Read(),"unknown content");
                Blocked(store.ForgetInvalid,"removing unrecognised file");
                Require(File.ReadAllBytes(path).SequenceEqual(bytes),"unrelated bytes modified");
            }
            original[original.Length-1]^=1;
            File.WriteAllBytes(path,original);
            Blocked(()=>store.Read(),"changed ciphertext");
            Blocked(()=>store.Delete(first),"normal remove of corrupted data");
            Blocked(()=>store.Save(first),"overwrite corrupted data");
            store.ForgetInvalid();
            Require(store.Read()==null,"damaged record not cleared");
            Directory.CreateDirectory(path);
            try
            {
                Blocked(()=>store.Read(),"reading a directory");
                Blocked(()=>store.Save(first),"replacing a directory");
                Blocked(store.ForgetInvalid,"clearing a directory");
            }
            finally { Directory.Delete(path); }
            var unchanged=Sample();
            unchanged.Persistent=false;
            unchanged.Enable=false;
            unchanged.Scale=0;
            store.Save(unchanged);
            Require(unchanged.Matches(store.Read()),"no scale or device change");
            store.Delete(unchanged);
            Require(!Directory.EnumerateFileSystemEntries(folder).Any(),"unexpected files");
        }
        private static int Main(string[] args)
        {
            var exe=Assembly.GetExecutingAssembly().Location;
            var id=args.Length==0 ? Guid.NewGuid() : Guid.ParseExact(args[0],"N");
            var root=Path.Combine(Path.GetDirectoryName(exe),"display-test-"+id.ToString("N"));
            var store=new DisplayRecord.Storage(root,Sid,BackupCatalog.CheckPath);
            if(args.Length!=0) { Verify(store.Read()); return 0; }
            var folder=Directory.CreateDirectory(Path.Combine(root,Sid)).FullName;
            try
            {
                Require(store.Read()==null,"absent on first use");
                store.Save(Sample());
                Require(store.Read().Persistent,"persistence flag lost");
                using(var child=Process.Start(new ProcessStartInfo(exe,id.ToString("N")) {
                    UseShellExecute=false,CreateNoWindow=true
                }))
                    Require(child.WaitForExit(15000) && child.ExitCode==0,"next process");
                var pending=store.Read();
                Verify(pending);
                store.Delete(pending);
                Require(store.Read()==null,"record not removed");
                InvalidValues(store);
                Integrity(store,folder,root);
                Console.WriteLine("PASS cross-process display record, stale/duplicate saves, bad settings, isolation and corruption (no monitor writes)");
                return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e.Message);return 1; }
            finally
            {
                File.Delete(Path.Combine(folder,DisplayRecord.FileName));
                Directory.Delete(folder);
                Directory.Delete(root);
            }
        }
    }
}
