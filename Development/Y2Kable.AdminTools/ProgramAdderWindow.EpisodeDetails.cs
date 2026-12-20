using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Y2Kable.AdminTools;

public partial class ProgramAdderWindow
{
    private bool _bulkDetailsUpdating;
    private void PasteEpisodeList_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning)return;
        try { ApplyEpisodeList(EpisodeDetailsList.Parse(Clipboard.GetText())); }
        catch(Exception ex){SetStatus(ex.Message,ErrorBrush);}
    }
    private void EpisodeList_KeyDown(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.V || Keyboard.Modifiers!=ModifierKeys.Control || _operationRunning)return;
        // Text fields retain ordinary paste; a full multi-line episode list also works while a cell is editing.
        try
        {
            var text=Clipboard.GetText();
            if(e.OriginalSource is TextBox && (!text.Contains('\n') || !System.Text.RegularExpressions.Regex.IsMatch(text,@"(?i)^\s*(?:season|s?\d+|-)\s*[/\t,]")))return;
            e.Handled=true;ApplyEpisodeList(EpisodeDetailsList.Parse(text));
        }
        catch(Exception ex){e.Handled=true;SetStatus(ex.Message,ErrorBrush);}
    }
    private async void LoadEpisodeList_Click(object sender,RoutedEventArgs e)
    {
        if(_operationRunning)return;
        var picker=new OpenFileDialog{Title="Open episode list",Filter="Episode lists|*.txt;*.csv;*.xlsx",CheckFileExists=true};
        if(picker.ShowDialog(DialogHost)!=true)return;
        SetBusy(true);
        try
        {
            var entries=await Task.Run(()=>EpisodeDetailsList.Load(picker.FileName));
            SetBusy(false);ApplyEpisodeList(entries);
        }
        catch(Exception ex){SetStatus(ex.Message,ErrorBrush);}
        finally{SetBusy(false);}
    }
    internal void ApplyEpisodeList(IReadOnlyList<EpisodeDetailsEntry> entries)
    {
        if(_operationRunning)return;
        if(_analysis is null)throw new InvalidDataException("Scan the program first, then paste the episode list.");
        if(!CandidateGrid.CommitEdit(DataGridEditingUnit.Cell,true)||!CandidateGrid.CommitEdit(DataGridEditingUnit.Row,true))return;
        // Items is the current sorted view, not the backing list and not SelectedItems.
        var targets=CandidateGrid.Items.OfType<ProgramCandidateRow>().Where(r=>r.IsIncluded && r.Kind==ProgramItemKind.Episode).ToArray();
        if(entries.Count!=targets.Length)throw new InvalidDataException($"The list has {entries.Count} episodes; the table has {targets.Length} included episodes. Nothing was applied. Check for missing or duplicate files; movies, specials and excluded files are skipped.");
        var showTitle=ShowTitleTextBox.Text.Trim();
        if(showTitle.Length==0)showTitle=_analysis.SuggestedTitle.Trim();
        if(showTitle.Length==0 && entries.Any(e=>string.IsNullOrWhiteSpace(e.Title)))throw new InvalidDataException("Enter the program title before importing a list with blank titles. Nothing was applied.");
        _bulkDetailsUpdating=true;
        try{for(int i=0;i<targets.Length;i++)targets[i].ApplyEpisodeDetails(entries[i],showTitle);}
        finally{_bulkDetailsUpdating=false;}
        RefreshAiringScopes();UpdateReviewSummary();UpdateImportAvailability();
        SetStatus($"Filled {targets.Length} episodes in table order. Review the table, then save. No files changed yet.",GoodBrush);
    }
}
