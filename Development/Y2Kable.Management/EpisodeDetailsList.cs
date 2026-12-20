using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace Y2Kable.AdminTools;

public sealed record EpisodeDetailsEntry(int Season,int Episode,string Title)
{
    public string? Description { get; init; }
    public bool KeepSeason { get; init; }
    public bool KeepEpisode { get; init; }
    public bool KeepTitle { get; init; }
    public bool KeepDescription { get; init; }
}
public static class EpisodeDetailsList
{
    public static EpisodeDetailsEntry[] Parse(string text)
    {
        if(text.Length>4_000_000)throw new InvalidDataException("The episode list is too large.");
        var lines=text.Replace("\r\n","\n").Replace('\r','\n').Split('\n').Where(l=>!string.IsNullOrWhiteSpace(l)).ToArray();
        if(lines.Length==0)throw new InvalidDataException("Paste season / episode / title / description, one episode per line. Title and description are optional.");
        var first=Regex.Match(lines[0],@"(?i)^\s*(?:season|s?\d+|-)\s*([/\t,])");
        if(!first.Success)throw new InvalidDataException("Use season / episode / title / description, or copy those columns from Excel. Title and description are optional.");
        var separator=first.Groups[1].Value[0];
        return Validate(lines.Select(line=>Delimited(line,separator,separator=='/'?4:int.MaxValue)).ToArray());
    }
    private static string[] Delimited(string line,char separator,int maxFields)
    {
        var cells=new List<string>();var cell=new StringBuilder();bool quote=false;
        for(int i=0;i<line.Length;i++)
        {
            var c=line[i];
            if(c=='"')
            {
                if(quote && i+1<line.Length && line[i+1]=='"'){cell.Append('"');i++;}
                else if(quote || cell.Length==0)quote=!quote;
                else cell.Append(c);
            }
            else if(c==separator && !quote && cells.Count<maxFields-1){cells.Add(cell.ToString());cell.Clear();}
            else cell.Append(c);
        }
        if(quote)throw new InvalidDataException("A quoted field is incomplete. Keep each episode on one line.");
        cells.Add(cell.ToString());return cells.ToArray();
    }
    private static EpisodeDetailsEntry[] Validate(string[][] rows)
    {
        var result=new List<EpisodeDetailsEntry>();int line=0;
        foreach(var cells in rows)
        {
            line++;
            if(cells.All(string.IsNullOrWhiteSpace))continue;
            var title=cells.Length>2?cells[2].Trim():"";
            var description=cells.Length>3?cells[3].Trim():"";
            if(result.Count==0 && cells.Length is >=2 and <=4 && cells[0].Trim().Equals("season",StringComparison.OrdinalIgnoreCase)
                && cells[1].Trim().Equals("episode",StringComparison.OrdinalIgnoreCase)
                && (title.Length==0 || title.Equals("title",StringComparison.OrdinalIgnoreCase))
                && (description.Length==0 || description.Equals("description",StringComparison.OrdinalIgnoreCase)))continue;
            var keepSeason=cells.Length>0 && cells[0].Trim()=="-";
            var keepEpisode=cells.Length>1 && cells[1].Trim()=="-";
            int season=0, episode=0;
            if(cells.Length is <2 or >4 || (!keepSeason && (!int.TryParse(Regex.Replace(cells[0].Trim(),"^[sS]", ""),out season) || season is <0 or >999)) ||
                (!keepEpisode && (!int.TryParse(Regex.Replace(cells[1].Trim(),"^[eE]", ""),out episode) || episode is <1 or >9999)) ||
                title.Length>1000 || title.Any(char.IsControl) || description.Length>20_000 || description.Any(char.IsControl))
                throw new InvalidDataException($"Line {line}: use season / episode / title / description. Use - to keep any field. Nothing was applied.");
            result.Add(new(season,episode,title){Description=description.Length==0?null:description,
                KeepSeason=keepSeason,KeepEpisode=keepEpisode,KeepTitle=title=="-",KeepDescription=description=="-"});
        }
        if(result.Count==0)throw new InvalidDataException("The list has no episodes.");
        if(result.Where(r=>!r.KeepSeason && !r.KeepEpisode).GroupBy(r=>(r.Season,r.Episode)).Any(g=>g.Count()>1))
            throw new InvalidDataException("The list repeats a season/episode number. Nothing was applied.");
        return result.ToArray();
    }
    public static EpisodeDetailsEntry[] Load(string path)
    {
        if(!Path.GetExtension(path).Equals(".xlsx",StringComparison.OrdinalIgnoreCase))return Parse(File.ReadAllText(path));
        using var zip=ZipFile.OpenRead(path);
        XDocument Read(string name)
        {
            var entry=zip.GetEntry(name) ?? throw new InvalidDataException("The Excel workbook is incomplete.");
            if(entry.Length>12_000_000)throw new InvalidDataException("The worksheet is too large.");
            using var stream=entry.Open();using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=12_000_000});
            return XDocument.Load(reader);
        }
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var workbook=Read("xl/workbook.xml");var sheet=workbook.Descendants(ns+"sheet").FirstOrDefault() ?? throw new InvalidDataException("The workbook has no worksheet.");
        var relationship=Read("xl/_rels/workbook.xml.rels").Root!.Elements().SingleOrDefault(e=>(string?)e.Attribute("Id")== (string?)sheet.Attribute(rel+"id"));
        if(relationship is null || (string?)relationship.Attribute("TargetMode")=="External")throw new InvalidDataException("Use a worksheet stored inside this workbook.");
        var target=(string?)relationship.Attribute("Target") ?? "";
        var sheetPath=target.StartsWith('/')?target.TrimStart('/'):"xl/"+target;
        if(sheetPath.Contains("..") || sheetPath.Contains('\\'))throw new InvalidDataException("Unsupported worksheet path.");
        var shared=zip.GetEntry("xl/sharedStrings.xml") is null?[]:Read("xl/sharedStrings.xml").Descendants(ns+"si").Select(e=>string.Concat(e.Descendants(ns+"t").Select(t=>t.Value))).ToArray();
        var rows=new List<string[]>();
        foreach(var row in Read(sheetPath).Descendants(ns+"row"))
        {
            var values=new string[]{"","","",""};
            foreach(var cell in row.Elements(ns+"c"))
            {
                if(cell.Element(ns+"f") is not null)throw new InvalidDataException("Copy and paste the Excel values, or use a worksheet without formulas.");
                var type=(string?)cell.Attribute("t");var raw=cell.Element(ns+"v")?.Value ?? "";
                var value=type=="inlineStr"?string.Concat(cell.Descendants(ns+"t").Select(t=>t.Value)):
                    type=="s" && int.TryParse(raw,out var index) && index>=0 && index<shared.Length?shared[index]:raw;
                var column=Regex.Match((string?)cell.Attribute("r") ?? "",@"^[A-Z]+").Value;
                if(column is "A" or "B" or "C" or "D")values[column[0]-'A']=value;
                else if(!string.IsNullOrWhiteSpace(value))throw new InvalidDataException("Use season, episode, optional title and optional description in columns A–D.");
            }
            rows.Add(values);
        }
        return Validate(rows.ToArray());
    }
}
