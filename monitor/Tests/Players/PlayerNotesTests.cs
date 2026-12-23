using System.Text.Json;
using LobbyWatch;
using Wc3.SimpleApi;

static class PlayerNotesTests
{
    public static void Run()
    {
        int checks = 0;
        void Check(bool ok, string why)
        {
            if (!ok)
                throw new Exception(why);
            checks++;
        }
        void Reject(Action action, string why)
        {
            try
            {
                action();
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                checks++;
                return;
            }
            throw new Exception(why);
        }
        BattleTag Tag(string name)
        {
            BattleTag.TryParse(name, out var tag);
            return tag!;
        }
        string root = Path.Combine(Path.GetTempPath(), "Players-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "players.json");
            var store = new PlayerNotesStore(path);
            var a = Tag("Fixture#1234");
            var b = Tag("Fixture#1111");
            Check(store.All().Count == 0 && !File.Exists(path), "opening does not create notes");
            var saved = store.Save(a, "Helpful teammate\nPlays late", true, null);
            var reopened = new PlayerNotesStore(path);
            Check(
                reopened.Find(Tag("fixture#1234")) == saved && reopened.Find(b) == null,
                "persist full account identity"
            );
            Check(store.Revision == 2 && store.Find(a)?.Avoid == true, "saving changes player-note revision");
            store.Save(b, "Different person", false, null);
            var beforeReload = store.All();
            long revision = store.Revision;
            store.Reload();
            Check(store.Revision == revision, "reloading unchanged notes preserves the revision used by player views");
            reopened.Save(a, "Edited", false, saved.Version);
            Check(new PlayerNotesStore(path).All().Count == 2, "concurrent writes retain unrelated identities");
            Reject(() => store.Save(a, "Stale edit", true, saved.Version), "stale edits rejected");
            store.Reload();
            Check(
                store.Revision == revision + 1
                    && store.Find(a)?.Note == "Edited"
                    && beforeReload.SequenceEqual(new[] { store.Find(b)!, saved }),
                "reloading another writer's edit advances the revision once and preserves older sorted snapshots"
            );
            saved = store.Find(a)!;
            Reject(() => store.Save(a, new string('x', 4001), false, saved.Version), "size bound");
            Reject(() => store.Save(a, "bad\0text", false, saved.Version), "no nulls");
            Check(
                store.Find(a) == saved && new PlayerNotesStore(path).Find(a) == saved,
                "rejected edits preserve notes"
            );
            using (var held = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Reject(() => store.Save(a, "contended", true, saved.Version), "concurrent writer fails visibly");
            saved = store.SaveWithRating(a, saved.Note, true, 4, saved.Version);
            Check(
                new PlayerNotesStore(path).Find(a)?.PersonalRating == 4,
                "personal rating persists with note and avoid flag"
            );
            saved = store.Save(a, "Edited by normal player editor", false, saved.Version);
            Check(saved.PersonalRating == 4, "normal note edits preserve the post-game personal rating");
            Reject(() => store.SaveWithRating(a, "bad rating", false, 6, saved.Version), "rating bounds enforced");
            Reject(
                () => store.SaveWithRating(a, "bad rating", false, 0, saved.Version),
                "unrated uses null, not an invalid zero rating"
            );
            saved = store.SaveWithRating(a, saved.Note, false, null, saved.Version);
            Check(saved.PersonalRating == null, "personal rating can be cleared without deleting the note");
            Check(
                JsonSerializer.Deserialize<PlayerNotesDocument>(File.ReadAllText(path))!.SchemaVersion == 2,
                "older apps cannot silently discard new personal ratings"
            );
            store.Delete(a, saved.Version);
            Check(
                new PlayerNotesStore(path).Find(a) == null && File.Exists(path + ".bak"),
                "delete persists with backup"
            );
            Check(Directory.GetFiles(root, "*.tmp").Length == 0, "temporary files removed");
            var snapshot = store.All();
            File.WriteAllText(path, "{broken");
            Reject(store.Reload, "corrupt file rejected");
            Check(store.All().SequenceEqual(snapshot), "failed reload preserves active notes");
            Reject(() => store.Save(a, "replacement", true, null), "corrupt file not overwritten");
            Check(File.ReadAllText(path) == "{broken", "corrupt original preserved");
            var duplicate = new PlayerNotesDocument(1, [saved, saved with { BattleTag = "fixture#1234" }]);
            File.WriteAllText(path, JsonSerializer.Serialize(duplicate));
            Reject(store.Reload, "duplicates rejected");
            File.WriteAllText(path, JsonSerializer.Serialize(duplicate with { SchemaVersion = 99, Players = [] }));
            Reject(store.Reload, "future schema rejected");
            File.WriteAllText(
                path,
                JsonSerializer.Serialize(duplicate with { Players = [saved with { BattleTag = "Nickname" }] })
            );
            Reject(store.Reload, "nickname not persistent identity");
            File.WriteAllText(path, JsonSerializer.Serialize(new PlayerNotesDocument(1, [saved])));
            var legacy = new PlayerNotesStore(path);
            Check(
                legacy.Find(a)?.Note == saved.Note && legacy.Find(a)?.PersonalRating == null,
                "legacy player notes load without inventing a rating"
            );
            legacy.SaveWithRating(a, saved.Note, saved.Avoid, 3, saved.Version);
            Check(
                new PlayerNotesStore(path).Find(a)?.PersonalRating == 3 && File.Exists(path + ".bak"),
                "first personal-rating save upgrades legacy notes with a backup"
            );
            var roster = new PlayerRoster();
            var now = DateTimeOffset.UtcNow;
            var lobby = new MenuSnapshot(MenuPhase.Lobby, MapFile: "Maps/Fixture.w3x");
            string message = LobbyPlayerTests.Message(LobbyPlayerTests.Human());
            roster.Apply(message, lobby, 4, now);
            Check(roster.Snapshot.Players.Count == 1 && roster.Snapshot.Connection == 4, "roster bound to connection");
            long generation = roster.Snapshot.Lobby;
            roster.Apply("{\"message\":\"GameLobbySetup\",\"payload\":{}}", lobby, 4, now);
            Check(roster.Snapshot.Players.Count == 1, "client cannot replace roster");
            roster.Apply(message, lobby, 4, now.AddSeconds(1));
            Check(roster.Snapshot.Lobby == generation, "refresh retains lobby lifetime");
            roster.Apply(message, lobby with { MapFile = "Maps/Fixture~1.w3x" }, 4, now.AddSeconds(2));
            Check(
                roster.Snapshot.Lobby == generation && roster.Snapshot.MapFile == "Maps/Fixture~1.w3x",
                "another path for the lobby's map is the same lobby"
            );
            roster.Apply(message, lobby with { LobbyStay = 9 }, 4, now.AddSeconds(3));
            Check(roster.Snapshot.Lobby != generation, "another lobby stay gets a fresh lifetime");
            generation = roster.Snapshot.Lobby;
            roster.Apply(message, lobby with { LobbyStay = 9 }, 4, now.AddSeconds(4));
            foreach (var phase in new[] { MenuPhase.Loading, MenuPhase.Playing, MenuPhase.Results })
            {
                roster.Apply(
                    LobbyPlayerTests.Message(LobbyPlayerTests.Human("Late#9999")),
                    lobby with
                    {
                        Phase = phase,
                    },
                    4,
                    now
                );
                Check(
                    roster.Snapshot.Frozen && roster.Snapshot.Players[0].Name == "Fixture#1234",
                    "late snapshots cannot replace frozen roster"
                );
            }
            roster.Apply("{}", new(MenuPhase.Browser), 4, now);
            Check(roster.Snapshot.Players.Count == 0 && roster.Snapshot.ObservedUtc == null, "browser clears roster");
            roster.Apply(message, lobby, 4, now);
            Check(roster.Snapshot.Lobby != generation, "next lobby gets fresh lifetime");
            roster.Reset(5);
            Check(roster.Snapshot.Players.Count == 0 && !roster.Snapshot.Frozen, "disconnect clears roster");
            roster.Apply(message, lobby, 5, now);
            roster.Apply("{\"messageType\":\"GameLobbySetup\",\"payload\":{}}", lobby, 5, now);
            Check(roster.Snapshot.Players.Count == 0, "malformed full setup clears stale roster");
            roster.Apply(message, lobby, 5, now);
            roster.Apply("{}", new(MenuPhase.Menus), 5, now);
            Check(roster.Snapshot.Players.Count == 0, "chat menus have no roster");
            Console.WriteLine($"{checks} player-notes checks passed.");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
