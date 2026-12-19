namespace Blackbox.Core;

/// <summary>
/// More titles for the launchers that publish no catalogue. The id is only a short name made from the title:
/// these are for browsing, and opening one goes to the launcher or its store.
/// </summary>
public static class ExtraGames
{
    private const string Epic = """
        Satisfactory;Hades;Hades II;Control;Alan Wake Remastered;Borderlands 3;Tiny Tina's Wonderlands;Kingdom Hearts III;Dead Island 2;The Outer Worlds;
        Metro Exodus;World War Z;Hitman World of Assassination;Untitled Goose Game;Celeste;Subnautica;Slime Rancher;Super Meat Boy Forever;Ooblets;Sifu;
        Darksiders III;Chivalry 2;Predecessor;The First Descendant;Unreal Tournament;Shadow of the Tomb Raider;Death Stranding;Dying Light 2 Stay Human;
        Cyberpunk 2077;The Witcher 3: Wild Hunt;Red Dead Redemption 2;Grand Theft Auto V;Hogwarts Legacy;Football Manager 2024;Kena: Bridge of Spirits;
        Remnant II;Saints Row;The Lord of the Rings: Return to Moria;Disco Elysium;Vampire Survivors;Palworld;Dead by Daylight;Sea of Stars;Lies of P;
        Alan Wake's American Nightmare;Among Us;Brotato;Cult of the Lamb;Dave the Diver;Hollow Knight;Inscryption;Outer Wilds;Returnal;Stray
        """;

    private const string Ubisoft = """
        Assassin's Creed;Assassin's Creed II;Assassin's Creed Brotherhood;Assassin's Creed Revelations;Assassin's Creed III Remastered;
        Assassin's Creed IV Black Flag;Assassin's Creed Rogue;Assassin's Creed Unity;Assassin's Creed Syndicate;Assassin's Creed Origins;
        Far Cry;Far Cry 2;Far Cry 3;Far Cry 3 Blood Dragon;Far Cry 4;Far Cry New Dawn;Far Cry Primal;Watch Dogs;Watch Dogs 2;The Division;
        Tom Clancy's Ghost Recon Wildlands;Tom Clancy's Ghost Recon Breakpoint;Tom Clancy's Splinter Cell Blacklist;Tom Clancy's Splinter Cell Conviction;
        Tom Clancy's Splinter Cell Chaos Theory;Tom Clancy's Rainbow Six Vegas 2;Rainbow Six Extraction;Trackmania;Riders Republic;The Crew 2;Steep;
        Immortals Fenyx Rising;Child of Light;Valiant Hearts: The Great War;Rayman Legends;Rayman Origins;South Park: The Stick of Truth;
        South Park: The Fractured but Whole;Prince of Persia: The Lost Crown;Prince of Persia: The Sands of Time;Anno 117: Pax Romana;Anno 2070;
        Anno 2205;Anno 1404 History Edition;The Settlers: New Allies;Might & Magic Heroes VII;Skull and Bones;XDefiant;Avatar: Frontiers of Pandora;
        Beyond Good & Evil 20th Anniversary Edition;Trials Rising;Monopoly Madness;Just Dance 2017;Brothers in Arms: Hell's Highway
        """;

    private const string Ea = """
        EA SPORTS FC 24;EA SPORTS FC 26;FIFA 23;Madden NFL 24;Madden NFL 26;EA SPORTS College Football 26;NHL 25;EA SPORTS WRC;F1 24;F1 25;
        Battlefield 1;Battlefield V;Battlefield 4;Battlefield 3;Battlefield Hardline;Star Wars Battlefront;Star Wars Battlefront II;
        Star Wars Jedi: Fallen Order;Star Wars Squadrons;Mass Effect Andromeda;Dragon Age: Inquisition;Dragon Age: Origins;Dead Space;Dead Space 2;
        Dead Space 3;Need for Speed Heat;Need for Speed Payback;Need for Speed Rivals;Need for Speed Most Wanted;Burnout Paradise Remastered;
        Titanfall;Titanfall 2;The Sims 3;Unravel;Unravel Two;A Way Out;Wild Hearts;Immortals of Aveum;Lost in Random;Tales of Kenzera: Zau;
        Plants vs. Zombies: Battle for Neighborville;Plants vs. Zombies Garden Warfare 2;Mirror's Edge Catalyst;Anthem;SimCity;Spore;Crysis 3;
        Command & Conquer Remastered Collection;Medal of Honor: Above and Beyond;Grid Legends;Dirt 5;PGA Tour;UFC 5;Super Mega Baseball 4
        """;

    private const string Xbox = """
        Halo: The Master Chief Collection;Halo Wars 2;Gears of War: Reloaded;Gears Tactics;Gears of War 4;Forza Horizon 4;Forza Motorsport;
        Sea of Thieves;Starfield;Fallout 4;Fallout 76;The Elder Scrolls V: Skyrim;The Elder Scrolls IV: Oblivion Remastered;The Elder Scrolls Online;
        DOOM Eternal;DOOM;Quake;Wolfenstein II: The New Colossus;Dishonored 2;Deathloop;Prey;Redfall;Hi-Fi Rush;Ghostwire: Tokyo;Psychonauts 2;
        Hellblade II;Ori and the Will of the Wisps;Ori and the Blind Forest;Cuphead;Minecraft Legends;Minecraft Dungeons;Pentiment;South of Midnight;
        The Outer Worlds 2;Ninja Gaiden 4;Keeper;Age of Empires II: Definitive Edition;Age of Empires III: Definitive Edition;Age of Mythology: Retold;
        Call of Duty: Black Ops 7;Call of Duty: Modern Warfare III;Diablo IV;Overwatch 2;Crash Bandicoot 4: It's About Time;Spyro Reignited Trilogy;
        Tony Hawk's Pro Skater 1 + 2;Sekiro: Shadows Die Twice;Persona 5 Royal;Persona 3 Reload;Like a Dragon: Infinite Wealth;Atomic Heart;
        Clair Obscur: Expedition 33;Lies of P;A Plague Tale: Requiem;High on Life;Palworld;Balatro;Hollow Knight: Silksong;Frostpunk 2
        """;

    private const string BattleNet = """
        Call of Duty: Warzone;Call of Duty: Black Ops 7;Call of Duty: Modern Warfare III;Call of Duty: Black Ops Cold War;Call of Duty: Vanguard;
        Call of Duty: Black Ops 4;World of Warcraft Classic;Diablo Immortal;StarCraft: Remastered;Warcraft III: Reforged;Warcraft Rumble;
        Warcraft Remastered;Warcraft II Remastered;Crash Bandicoot 4: It's About Time;Avowed;The Outer Worlds 2;Sea of Thieves;Doom: The Dark Ages
        """;

    private const string Riot = "Teamfight Tactics;Riftbound";

    public static IEnumerable<CatalogEntry> All()
    {
        foreach (var (platform, list) in new[] { (Platform.Epic, Epic), (Platform.Ubisoft, Ubisoft), (Platform.EA, Ea), (Platform.Xbox, Xbox), (Platform.BattleNet, BattleNet), (Platform.Riot, Riot) })
            foreach (var title in list.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                yield return new CatalogEntry(platform, Game.Normalize(title), title);
    }
}
