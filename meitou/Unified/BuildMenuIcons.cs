using Meitou.Game.Rendering.Ui;

namespace Nue.Unified;

internal static class BuildMenuIcons
{
    private enum Symbol
    {
        House, Tent, Hammer, Shield, Sprout, Food, Chair, Lantern, Pickaxe, Power,
        Crate, Bench, Loom, Forge, Bed, Door, Turret, Water, Research, Road
    }

    private const int Cell = 64;
    private const int Columns = 5;
    private static string texture = "";
    private static string selectedTexture = "";

    internal static void Load(string folder)
    {
        texture = LoadTexture(folder, "nue_build_menu_icons.png");
        selectedTexture = LoadTexture(folder, "nue_build_menu_icons_selected.png");
    }

    private static string LoadTexture(string folder, string file) =>
        UiPainter.IconTexture(UiThemes.Asset(file, Path.Combine(folder, "gui", "gfx", "Skimsands", file)));

    internal static Dictionary<string, string> Properties(string category, string? building = null, bool selected = false)
    {
        Symbol symbol = building is null ? Category(category) : Building(building, category);
        int index = (int)symbol;
        return new()
        {
            ["ImageTexture"] = selected ? selectedTexture : texture,
            ["ImageRect"] = FormattableString.Invariant($"{index % Columns * Cell} {index / Columns * Cell} {Cell} {Cell}")
        };
    }

    private static Symbol Category(string name) => name.Trim().ToLowerInvariant() switch
    {
        "camping" => Symbol.Tent,
        "crafting" or "industry" => Symbol.Hammer,
        "defence" or "defense" or "walls" => Symbol.Shield,
        "farming" => Symbol.Sprout,
        "food" or "cooking" => Symbol.Food,
        "interior" or "furniture" => Symbol.Chair,
        "lights" or "lighting" => Symbol.Lantern,
        "mining" => Symbol.Pickaxe,
        "power" => Symbol.Power,
        "storage" => Symbol.Crate,
        "research" or "tech" => Symbol.Research,
        "water" => Symbol.Water,
        "roads" => Symbol.Road,
        _ => Symbol.House
    };

    private static Symbol Building(string name, string category)
    {
        name = name.ToLowerInvariant();
        if (name.Contains("loom")) return Symbol.Loom;
        if (name.Contains("forge") || name.Contains("smith") || name.Contains("furnace") ||
            name.Contains("smelter")) return Symbol.Forge;
        if (name.Contains("research")) return Symbol.Research;
        if (name.Contains("bench") || name.Contains("workshop")) return Symbol.Bench;
        if (name.Contains("bed")) return Symbol.Bed;
        if (name.Contains("gate") || name.Contains("door")) return Symbol.Door;
        if (name.Contains("turret") || name.Contains("harpoon")) return Symbol.Turret;
        if (name.Contains("lamp") || name.Contains("torch") || name.Contains("lantern")) return Symbol.Lantern;
        if (name.Contains("well") || name.Contains("water")) return Symbol.Water;
        if (name.Contains("storage") || name.Contains("crate") || name.Contains("barrel")) return Symbol.Crate;
        return Category(category);
    }
}
