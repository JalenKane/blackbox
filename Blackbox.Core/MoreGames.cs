namespace Blackbox.Core;

/// <summary>
/// The browsable catalog. Each line is "title|id"; Steam ids are store app ids.
/// Entries only become INSTALLED when a launcher scan finds them.
/// </summary>
public static class MoreGames
{
    private const string Steam = """
        Counter-Strike 2|730
        Dota 2|570
        PUBG: BATTLEGROUNDS|578080
        Grand Theft Auto V|271590
        Red Dead Redemption 2|1174180
        Elden Ring|1245620
        Baldur's Gate 3|1086940
        Helldivers 2|553850
        Marvel Rivals|2767030
        Team Fortress 2|440
        Warframe|230410
        Destiny 2|1085660
        Path of Exile 2|2694490
        Rust|252490
        ARK: Survival Ascended|2399830
        DayZ|221100
        Valheim|892970
        Palworld|1623730
        Terraria|105600
        Stardew Valley|413150
        Garry's Mod|4000
        Left 4 Dead 2|550
        Portal 2|620
        Half-Life: Alyx|546560
        Among Us|945360
        Phasmophobia|739630
        Lethal Company|1966720
        Sea of Thieves|1172620
        Dead by Daylight|381210
        Monster Hunter Wilds|2246340
        Monster Hunter: World|582010
        Black Myth: Wukong|2358720
        Hogwarts Legacy|990080
        God of War|1593500
        Marvel's Spider-Man Remastered|1817070
        The Last of Us Part I|1888930
        Horizon Zero Dawn|1151640
        Ghost of Tsushima|2215430
        Sekiro: Shadows Die Twice|814380
        Dark Souls III|374320
        Armored Core VI|1888160
        Resident Evil 4|2050650
        Resident Evil Village|1196590
        Devil May Cry 5|601150
        Street Fighter 6|1364780
        Tekken 8|1778820
        Mortal Kombat 1|1971870
        Forza Motorsport|2440510
        F1 24|2488620
        Euro Truck Simulator 2|227300
        BeamNG.drive|284160
        Assetto Corsa|244210
        Hades|1145360
        Hades II|1145350
        Hollow Knight|367520
        Hollow Knight: Silksong|1030300
        Celeste|504230
        Cuphead|268910
        The Elder Scrolls V: Skyrim|489830
        Fallout 4|377160
        Starfield|1716740
        No Man's Sky|275850
        Subnautica|264710
        Satisfactory|526870
        Factorio|427520
        RimWorld|294100
        Cities: Skylines II|949230
        Sid Meier's Civilization VI|289070
        Total War: WARHAMMER III|1142710
        Disco Elysium|632470
        Slay the Spire|646570
        Balatro|2379780
        Vampire Survivors|1794680
        Deep Rock Galactic|548430
        Risk of Rain 2|632360
        R.E.P.O.|3241660
        PEAK|3527290
        Schedule I|3164500
        ARC Raiders|1808500
        Battlefield V|1238810
        Call of Duty: Modern Warfare III|1938090
        Delta Force|2507950
        The Finals|2073850
        Overcooked! 2|728880
        Clair Obscur: Expedition 33|1903340
        Kingdom Come: Deliverance II|1771300
        S.T.A.L.K.E.R. 2|1643320
        Frostpunk 2|1601580
        Dying Light 2|534380
        Ready or Not|1144200
        Hell Let Loose|686810
        War Thunder|236390
        Lost Ark|1599340
        The Forest|242760
        Sons of the Forest|1326470
        Raft|648800
        """;

    private const string Epic = """
        Fortnite|Fortnite|fortnite
        Rocket League|Sugar|rocket-league
        Fall Guys|fallguys|fall-guys
        Alan Wake 2|alan-wake-2|alan-wake-2
        Genshin Impact|genshin-impact|genshin-impact
        Honkai: Star Rail|honkai-star-rail|honkai-star-rail
        Zenless Zone Zero|zenless-zone-zero|zenless-zone-zero
        Wuthering Waves|wuthering-waves
        """;

    private const string Riot = """
        VALORANT|valorant
        League of Legends|league_of_legends
        Legends of Runeterra|bacon
        2XKO|lion
        """;

    private const string BattleNet = """
        Overwatch 2|Pro
        Diablo IV|Fen
        Diablo III|D3
        Diablo II: Resurrected|OSI
        World of Warcraft|WoW
        Hearthstone|WTCG
        StarCraft II|S2
        Heroes of the Storm|Hero
        """;

    private const string Ubisoft = """
        Tom Clancy's Rainbow Six Siege|rainbow-six-siege
        Far Cry 6|far-cry-6
        Far Cry 5|far-cry-5
        Assassin's Creed Shadows|ac-shadows
        Assassin's Creed Valhalla|ac-valhalla
        Assassin's Creed Mirage|ac-mirage
        Assassin's Creed Odyssey|ac-odyssey
        Watch Dogs: Legion|watch-dogs-legion
        The Crew Motorfest|crew-motorfest
        Tom Clancy's The Division 2|division-2
        For Honor|for-honor
        Anno 1800|anno-1800
        Star Wars Outlaws|star-wars-outlaws
        """;

    private const string Ea = """
        Apex Legends|apex-legends
        EA SPORTS FC 25|ea-sports-fc
        Battlefield 6|battlefield-6
        Battlefield 2042|battlefield-2042
        Madden NFL 25|madden-25
        The Sims 4|sims-4
        Need for Speed Unbound|nfs-unbound
        It Takes Two|it-takes-two
        Split Fiction|split-fiction
        Dragon Age: The Veilguard|veilguard
        Star Wars Jedi: Survivor|jedi-survivor
        Mass Effect Legendary Edition|mass-effect-le
        Skate|skate
        """;

    private const string Xbox = """
        Forza Horizon 5|forza-horizon-5
        Halo Infinite|halo-infinite
        Gears 5|gears-5
        Microsoft Flight Simulator|flight-simulator
        Age of Empires IV|aoe4
        Grounded|grounded
        Avowed|avowed
        Indiana Jones and the Great Circle|indiana-jones
        DOOM: The Dark Ages|doom-dark-ages
        Call of Duty: Black Ops 6|cod-bo6
        State of Decay 2|state-of-decay-2
        Fable Anniversary|fable-anniversary
        """;

    private const string Gog = """
        Cyberpunk 2077|cyberpunk-2077
        The Witcher 3: Wild Hunt|witcher-3
        Kingdom Come: Deliverance|kingdom-come
        Divinity: Original Sin 2|divinity-2
        Control|control
        Fallout: New Vegas|fallout-nv
        Heroes of Might and Magic III|homm3
        """;

    public static IEnumerable<CatalogEntry> All()
    {
        foreach (var (platform, block) in new[]
                 {
                     (Platform.Steam, Steam), (Platform.Epic, Epic), (Platform.Riot, Riot), (Platform.BattleNet, BattleNet),
                     (Platform.Ubisoft, Ubisoft), (Platform.EA, Ea), (Platform.Xbox, Xbox), (Platform.Gog, Gog)
                 })
            foreach (var line in block.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                var p = line.Split('|');
                yield return new(platform, p[1], p[0], p.Length > 2 ? p[2] : null);
            }
    }
}
