using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace LocalAceSwitch
{
    internal static class RuleProbe
    {
        private static int Main(string[] args)
        {
            try
            {
                if (args.Length != 2) throw new ArgumentException("Expected an operation and a file.");
                RuleChannel channel;
                switch (args[0])
                {
                    case "--online": case "--verify": channel=RuleChannel.Discovery; break;
                    case "--online-launchers": case "--verify-launchers": case "--validate-launchers":
                        channel=RuleChannel.Launchers; break;
                    case "--online-profiles": case "--verify-profiles": case "--validate-profiles":
                        channel=RuleChannel.Profiles; break;
                    default: throw new ArgumentException("Use --verify or --online, optionally with -launchers or -profiles. Unsigned sources: --validate-launchers or --validate-profiles.");
                }
                var bytes = RuleDocument.ReadSmall(Path.GetFullPath(args[1]));
                if (args[0].StartsWith("--validate-",StringComparison.Ordinal))
                {
                    string text=RuleDocument.LauncherText(bytes);
                    if (text.EndsWith("\n",StringComparison.Ordinal)) text=text.Substring(0,text.Length-1);
                    if (text.IndexOf('\r')>=0) throw new InvalidDataException("Invalid source line endings.");
                    var entries=text.Split('\n');
                    int count=channel==RuleChannel.Profiles ? LauncherProfiles.Parse(1,entries).Count :
                        LauncherRules.Parse(1,entries).Count;
                    Console.WriteLine("VALID UNSIGNED {0} source entries={1} (syntax only, not activated)",channel,count);
                    return 0;
                }
                if (args[0].StartsWith("--online",StringComparison.Ordinal))
                {
                    var remote = channel==RuleChannel.Profiles ? UpdateClient.FetchProfiles(RuleDocument.Limit,CancellationToken.None,null) :
                        channel==RuleChannel.Launchers ? UpdateClient.FetchLaunchers(RuleDocument.Limit,CancellationToken.None,null) :
                        UpdateClient.FetchRules(RuleDocument.Limit,CancellationToken.None,null);
                    if (!remote.SequenceEqual(bytes)) throw new InvalidDataException("Live rules differ from the signed file.");
                    bytes=remote;
                }
                var doc = RuleDocument.VerifyChannel(bytes,FeedKey.Xml,channel);
                string name=channel==RuleChannel.Profiles ? "profiles P" : channel==RuleChannel.Launchers ? "launchers L" : "rules R";
                Console.WriteLine("PASS {0}{1} entries={2} SHA256={3}",name,doc.Revision,doc.Count,doc.Digest);
                return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        }
    }
}
