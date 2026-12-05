using System;
using System.Collections.Generic;
using System.Globalization;

namespace MosaicConsole
{
    internal sealed class TriPreviewStatus
    {
        internal byte Requested, Active, Shown;
        internal uint DesiredModel, LoadedModel, Source, Displayed, Error, Hold;
        internal bool Switching { get { return Requested != Active || Active != Shown || Hold != 0; } }

        internal static TriPreviewStatus Parse(string line)
        {
            if (line == null || !line.StartsWith("PREVIEW ", StringComparison.Ordinal)) return null;
            Dictionary<string,uint> fields = new Dictionary<string,uint>(StringComparer.Ordinal);
            foreach (string token in line.Substring(8).Split(new[] {' '}, StringSplitOptions.RemoveEmptyEntries))
            {
                int at = token.IndexOf('='); uint value;
                if (at <= 0) return null;
                string name=token.Substring(0,at), raw=token.Substring(at+1);
                bool ok=raw.StartsWith("0x",StringComparison.OrdinalIgnoreCase)
                    ? UInt32.TryParse(raw.Substring(2),NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out value)
                    : UInt32.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out value);
                if (!ok || fields.ContainsKey(name)) return null;
                fields.Add(name,value);
            }
            foreach (string name in new[] {"request","active","shown","desired","loaded","source","displayed","error","hold"})
                if (!fields.ContainsKey(name)) return null;
            if (fields["request"]>1 || fields["active"]>1 || fields["shown"]>1 || fields["desired"]>2 ||
                (fields["loaded"]>2 && fields["loaded"]!=UInt32.MaxValue)) return null;
            return new TriPreviewStatus { Requested=(byte)fields["request"], Active=(byte)fields["active"], Shown=(byte)fields["shown"],
                DesiredModel=fields["desired"], LoadedModel=fields["loaded"], Source=fields["source"], Displayed=fields["displayed"],
                Error=fields["error"], Hold=fields["hold"] };
        }

        internal static bool SupportsCommands(string line)
        {
            if (line == null || !line.StartsWith("HELP ",StringComparison.Ordinal)) return false;
            string commandList=null;
            foreach (string token in line.Split(' ')) if (token.StartsWith("commands=",StringComparison.Ordinal)) commandList=token.Substring(9);
            if (commandList==null) return false;
            var commands=new HashSet<string>(commandList.Split(','),StringComparer.OrdinalIgnoreCase);
            return commands.Contains("p:preview") && commands.Contains("e:effect") && commands.Contains("v:preview_status");
        }
    }
}
