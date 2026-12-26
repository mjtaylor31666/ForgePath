using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace ForgePath;

/// <summary>Reopens the real in-game crafting notebook, never toggles an already
/// open window, and verifies the intended recipe has loaded before Artisan starts.</summary>
internal unsafe sealed class CraftingMenu(IGameGui gui)
{
    private AtkUnitBase* Addon => gui.GetAddonByName<AtkUnitBase>("RecipeNote");

    private bool IsVisible(string name)
    {
        var addon = gui.GetAddonByName<AtkUnitBase>(name);
        return addon != null && addon->IsVisible;
    }

    public bool Visible => IsVisible("RecipeNote");
    public bool SynthesisActive => IsVisible("Synthesis") || IsVisible("SynthesisSimple");

    public bool ReadyForJob(uint job)
    {
        var agent = AgentRecipeNote.Instance();
        var note = RecipeNote.Instance();
        return job is >= 8 and <= 15 && Visible && Addon->IsReady && agent != null &&
            agent->SelectedCraftType == job - 8 && note != null && note->IsRecipeListReady && note->RecipeList != null;
    }

    public bool ReadyFor(uint recipeId)
    {
        var addon = Addon;
        if (addon == null || !addon->IsVisible || !addon->IsReady) return false;
        var note = RecipeNote.Instance();
        if (note == null || !note->IsRecipeListReady || note->RecipeList == null ||
            note->RecipeList->Recipes == null) return false;
        var selected = note->RecipeList->SelectedRecipe;
        return selected != null && selected->RecipeId == recipeId;
    }

    public void Open(uint? recipeId = null)
    {
        var agent = AgentRecipeNote.Instance();
        if (agent == null) return;
        if (recipeId is uint id)
            agent->OpenRecipeByRecipeId(id);
        else if (!Visible)
            agent->Show();
    }

    public void Close()
    {
        var addon = Addon;
        if (addon != null && addon->IsVisible && addon->IsReady && !SynthesisActive)
            addon->Close(true);
    }
}
