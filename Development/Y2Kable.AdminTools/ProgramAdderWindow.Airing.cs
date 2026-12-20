using System.Windows.Controls;
using Y2Kable.Core;
namespace Y2Kable.AdminTools;
public partial class ProgramAdderWindow
{
    private bool _airingUpdating;
    private sealed record AiringScope(string Label,int? Season) { public override string ToString()=>Label; }
    private void RefreshAiringScopes()
    {
        var seasons = _rows.Where(r=>r.Season.HasValue).Select(r=>r.Season!.Value).Distinct().Order().ToArray();
        if (AiringScopeCombo.ItemsSource is AiringScope[] existing && existing.Skip(1).Select(s=>s.Season!.Value).SequenceEqual(seasons)) return;
        _airingUpdating=true;
        var old=(AiringScopeCombo.SelectedItem as AiringScope)?.Season;
        var scopes=new[]{new AiringScope("Whole series",null)}.Concat(seasons.Select(s=>new AiringScope($"Season {s}",s))).ToArray();
        AiringScopeCombo.ItemsSource=scopes; AiringScopeCombo.SelectedItem=scopes.FirstOrDefault(s=>s.Season==old)??scopes[0];
        _airingUpdating=false;RefreshAiringDefault();
    }
    private void AiringScope_Changed(object sender,SelectionChangedEventArgs e) { if(!_airingUpdating)RefreshAiringDefault(); }
    private void RefreshAiringDefault()
    {
        if(AiringDefaultCombo is null||AiringScopeCombo.SelectedItem is not AiringScope scope)return;
        _airingUpdating=true;
        var choices=scope.Season.HasValue?new[]{new AiringChoice(null,"Use default — "+AiringFrequency.Label(AiringFrequency.Read(_showTags)??50))}.Concat(AiringFrequency.Choices).ToArray():AiringFrequency.Choices;
        AiringDefaultCombo.ItemsSource=choices;
        var weight=AiringFrequency.Read(_showTags,scope.Season)??(scope.Season.HasValue?(int?)null:50);
        AiringDefaultCombo.SelectedItem=choices.Single(c=>c.Weight==weight);_airingUpdating=false;
    }
    private void AiringDefault_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(_airingUpdating||_operationRunning||AiringScopeCombo.SelectedItem is not AiringScope scope||AiringDefaultCombo.SelectedItem is not AiringChoice choice)return;
        CommitPreview();_showTags=AiringFrequency.Set(_showTags,choice.Weight,scope.Season);_showTagsEdited=true;
        foreach(var row in _rows)row.SetInheritedTags(_showTags);
        UpdateReviewSummary();
    }
}
