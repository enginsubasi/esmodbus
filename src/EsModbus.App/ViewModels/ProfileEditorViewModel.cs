using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EsModbus.Core.Profiles;
using EsModbus.Core.Validation;

namespace EsModbus.App.ViewModels;

public sealed partial class ProfileEditorViewModel : ObservableObject
{
    private readonly ProfileStore store;

    [ObservableProperty]
    private DeviceProfile? selectedProfile;

    [ObservableProperty]
    private TagDefinition? selectedTag;

    [ObservableProperty]
    private string? statusMessage;

    public ProfileEditorViewModel(ProfileStore store)
    {
        this.store = store;
        Reload();
    }

    public ObservableCollection<DeviceProfile> Profiles { get; } = [];

    public ObservableCollection<TagDefinition> Tags { get; } = [];

    public ObservableCollection<PollGroupDefinition> PollGroups { get; } = [];

    partial void OnSelectedProfileChanged(DeviceProfile? value)
    {
        Tags.Clear();
        PollGroups.Clear();

        if (value is null)
        {
            return;
        }

        foreach (TagDefinition tag in value.Tags)
        {
            Tags.Add(tag);
        }

        foreach (PollGroupDefinition group in value.PollGroups)
        {
            PollGroups.Add(group);
        }
    }

    [RelayCommand]
    public void NewProfile()
    {
        var profile = new DeviceProfile
        {
            Id = $"profile-{Guid.NewGuid().ToString("N")[..6]}",
            Name = "New profile",
            PollGroups = [new PollGroupDefinition { Name = "default", IntervalMs = 1000 }],
        };

        Profiles.Add(profile);
        SelectedProfile = profile;
    }

    [RelayCommand]
    public void AddTag()
    {
        if (SelectedProfile is null)
        {
            return;
        }

        Tags.Add(new TagDefinition
        {
            Name = $"tag{Tags.Count + 1}",
            PollGroup = PollGroups.FirstOrDefault()?.Name ?? "default",
        });
    }

    [RelayCommand]
    public void RemoveTag()
    {
        if (SelectedTag is not null)
        {
            Tags.Remove(SelectedTag);
        }
    }

    [RelayCommand]
    public void AddPollGroup() =>
        PollGroups.Add(new PollGroupDefinition
        {
            Name = $"group{PollGroups.Count + 1}",
            IntervalMs = 1000,
        });

    [RelayCommand]
    public void ImportCsv()
    {
        if (SelectedProfile is null)
        {
            StatusMessage = "Select or create a profile first.";
            return;
        }

        var window = new Views.CsvImportWindow
        {
            Owner = System.Windows.Application.Current.MainWindow,
        };

        if (window.ShowDialog() != true || window.ViewModel.ImportedTags is null)
        {
            return;
        }

        // Matches ProfileValidator.Validate's OrdinalIgnoreCase duplicate-name check: dedup must use
        // the same equality rule the save-time validator uses, or an import that looks
        // clean (no case-only collision detected here) can still get refused on Save.
        HashSet<string> existing = new(
            Tags.Select(tag => tag.Name), StringComparer.OrdinalIgnoreCase);
        int added = 0;
        int skipped = 0;

        foreach (TagDefinition tag in window.ViewModel.ImportedTags)
        {
            // A duplicate name would fail validation on save, so refuse it here.
            if (!existing.Add(tag.Name))
            {
                skipped++;
                continue;
            }

            Tags.Add(tag);
            added++;
        }

        // Imported tags may name poll groups the profile does not have yet. Same
        // equality rule as above, for the same reason - including Distinct(): an
        // ordinal Distinct() paired with a case-insensitive groups.Contains() check
        // is exactly the mismatch this rule exists to prevent. groups itself is
        // never updated inside this loop, so an ordinal Distinct() previously let a
        // CSV naming both "Fast" and "fast" add TWO new PollGroupDefinitions here,
        // neither one caught by the other's presence.
        HashSet<string> groups = new(
            PollGroups.Select(group => group.Name), StringComparer.OrdinalIgnoreCase);

        foreach (string missing in Tags
            .Select(tag => tag.PollGroup)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(g => !groups.Contains(g)))
        {
            PollGroups.Add(new PollGroupDefinition { Name = missing, IntervalMs = 1000 });
        }

        StatusMessage = $"Imported {added} tags, skipped {skipped} duplicates. Press Save to persist.";
    }

    [RelayCommand]
    public void Save()
    {
        if (SelectedProfile is not DeviceProfile profile)
        {
            return;
        }

        profile.Tags = [.. Tags];
        profile.PollGroups = [.. PollGroups];

        if (ProfileValidator.Validate(profile) is string problem)
        {
            StatusMessage = problem;
            return;
        }

        store.Save(profile);
        StatusMessage = $"Saved '{profile.Id}'.";
    }

    [RelayCommand]
    public void Delete()
    {
        if (SelectedProfile is not DeviceProfile profile)
        {
            return;
        }

        MessageBoxResult result = MessageBox.Show(
            $"Delete profile '{profile.Id}'? This cannot be undone.",
            "Delete profile",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        store.Delete(profile.Id);
        Profiles.Remove(profile);
        SelectedProfile = null;
        StatusMessage = $"Deleted '{profile.Id}'.";
    }

    private void Reload()
    {
        Profiles.Clear();

        foreach (DeviceProfile profile in store.LoadAll())
        {
            Profiles.Add(profile);
        }

        // Every failed file must be reported, not just the last one: a batch edit or
        // botched import can corrupt several profiles at once, and a technician with
        // one bad profile still needs to see all the others by path.
        if (store.LastErrors.Count > 0)
        {
            StatusMessage = string.Join(
                "; ", store.LastErrors.Select(error => $"Could not load {error.Path}."));
        }
    }
}
