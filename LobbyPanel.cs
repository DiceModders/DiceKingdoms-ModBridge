using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DiceModders.ModCore;
using DiceModders.UiKit;
using DiceModders.UiKit.Native;
using Core = DiceModders.ModCore.ModCore;   // the class and its namespace share a name

namespace DiceModders.ModBridge;

/// <summary>
/// The "Mods" part of the lobby's settings box: everything mods let the host set, as one ordered list with one line per feature - its name, its
/// on/off tick when it has one, and [Open] for its other settings (<see cref="GroupWindow"/>, or the mod's own window). Descriptions are tooltips.
/// The lines come from ModCore's rules and headings and from the blocks mods add to the lobby page themselves (UiKit hands those over,
/// <c>Settings.Gather</c>), sorted into sections: our own mods by <see cref="Places"/>, others by the section they ask for, else "Other".
/// The host edits, everybody else sees the host's values. Rows keep the value they were given, so every ModCore event that can change one ends in
/// <see cref="Refresh"/>; the list is made again only when its lines change (<see cref="_signature"/>).
/// </summary>
internal static class LobbyPanel {
	private static readonly string[] Sections = { LobbySections.World, LobbySections.Buildings, LobbySections.Gameplay, LobbySections.Match, LobbySections.Other };

	private sealed record Place(string Section, int Order, string Tip = null);

	/// <summary>Where our own mods are listed, whatever their version: a heading by its key, a rule without a heading by its key, a settings block by its id.</summary>
	private static readonly Dictionary<string, Place> Places = new() {
		["mod.lobbyrules.islands"] = new(LobbySections.World, 10),
		["org.dicemodders.dicekingdoms.lobbyrules.lobby"] = new(LobbySections.World, 20),   // Game values
		["lobbyrules.units"] = new(LobbySections.World, 21),                                // its two ticks, for a Lobby Rules that does not show them itself
		["lobbyrules.balance"] = new(LobbySections.World, 22),
		["mod.limits"] = new(LobbySections.Buildings, 10),
		["org.dicemodders.dicekingdoms.techlimits.lobby"] = new(LobbySections.Buildings, 20),
		["mod.casino"] = new(LobbySections.Gameplay, 10),
		["mod.upkeep"] = new(LobbySections.Gameplay, 20),
		["mod.revive"] = new(LobbySections.Gameplay, 30),
		["mod.speedup"] = new(LobbySections.Match, 10),
		["tweaks.anonymousAttacks"] = new(LobbySections.Match, 20),
		["org.dicemodders.dicekingdoms.cheats.lobby"] = new(LobbySections.Match, 30, "tip.forceReady"),
		["mod.cheats"] = new(LobbySections.Match, 40),
	};

	/// <summary>Headings whose mod opens its own settings window from a block of its own: the block's button becomes the heading's [Open].</summary>
	private static readonly Dictionary<string, string> OwnWindows = new() { ["mod.casino"] = "org.dicemodders.dicekingdoms.casino.lobby" };

	/// <summary>One line of the list. <see cref="Text"/> is what it is drawn from (a change makes the list again).</summary>
	private sealed record Line(string Section, int Order, string Text, Action<SettingsBlockHandle> Draw);

	private static UiScope _scope;
	private static SettingsBlockHandle _block;
	private static string _signature;
	private static readonly List<Action> Updaters = new();
	private static readonly HashSet<ILobbyRule> Subscribed = new();
	private static bool _refreshing;

	public static void Install(UiScope scope) {
		_scope = scope;
		_scope.Native.Settings.Gather(SettingsPage.Lobby, Rebuild);
		Rebuild();
		Core.Lobby.Rules.Registered += _ => Rebuild();
		Core.Lobby.Groups.Changed += Rebuild;          // a rule moved under a heading or to another section
		Core.Texts.LanguageChanged += Rebuild;         // rows keep the text they were made with
		Core.Lobby.Changed += Refresh;
		Core.Match.Started += Refresh;
		Core.Match.Ended += Refresh;
	}

	// ------------------------------------------------------------------ the list

	private static void Rebuild() {
		foreach (var rule in Core.Lobby.Rules.All) Subscribe(rule);   // text rules too: their changes can lock rows (LockNote)

		var lines = Collect();
		string signature = Core.Texts.Language + "\n" + string.Join("\n", lines.Select(l => l.Section + "|" + l.Text));
		if (_block != null && !_block.IsDisposed && signature == _signature) { Refresh(); return; }

		GroupWindow.Close();   // its rows were made with the old rules and texts
		_block?.Dispose();
		Updaters.Clear();
		_signature = signature;
		_block = _scope.Native.Settings.AddBlock(new SettingsBlockSpec {
			Id = "modbridge.lobby", Page = SettingsPage.Lobby, Title = Tx.T("panel.title"), Order = 1000, Compact = true,
			Build = block => Draw(block, lines),
		});
		Refresh();
	}

	private static void Draw(SettingsBlockHandle block, List<Line> lines) {
		var warnings = block.AddInfo("");
		if (warnings != null) {
			string shown = null;
			Updaters.Add(() => {
				string text = string.Join("\n", Core.Lobby.Compatibility.Warnings);
				if (text == shown) return;
				shown = text;
				warnings.SetText("<color=#FF8C66>" + text + "</color>").SetVisible(text.Length > 0);
			});
		}
		block.AddFeature(Tx.T("presets.block"), null, null, Tx.T("rules.open"), PresetsWindow.Toggle)?.SetTooltip(Tx.T("presets.help"));

		string section = null;
		foreach (var line in lines) {
			if (line.Section != section) {
				section = line.Section;
				block.AddSection(Tx.T("section." + section));
			}
			// one line that cannot be drawn must not take the whole list with it
			try { line.Draw(block); }
			catch (Exception e) { Plugin.Log.LogWarning("lobby settings: could not list '" + line.Text + "': " + e); }
		}
	}

	/// <summary>Every line, in order: by section, then by the known order, then as registered.</summary>
	private static List<Line> Collect() {
		var lines = new List<Line>();
		var blocks = new List<SettingsBlockHandle>(_scope.Native.Settings.GatheredBlocks(SettingsPage.Lobby));

		foreach (var heading in Core.Lobby.Groups.All) {
			var rules = heading.Rules.Where(CanShow).ToList();
			if (rules.Count == 0) continue;
			SettingsRowHandle own = null;
			if (OwnWindows.TryGetValue(heading.Key, out var id)) {
				var window = blocks.Find(b => b.Id == id);
				own = window?.Rows.FirstOrDefault(r => r.HasButton);
				if (own != null) blocks.Remove(window);
			}
			var on = SwitchOf(heading, rules);
			var place = PlaceOf(heading.Key, heading.Section ?? (heading.Civilization != null ? LobbySections.Gameplay : null), heading.Order);
			string label = on != null && rules.Count == 1 ? Label(on, heading) : heading.Title;
			bool opens = own != null || rules.Count > (on != null ? 1 : 0);
			lines.Add(new Line(place.Section, place.Order, $"{heading.Key}|{label}|{on?.Key}|{opens}|{IdOf(own)}", b => DrawHeading(b, heading, label, on, opens, own)));
		}

		var single = Core.Lobby.Rules.All.Where(r => r.Group == null && CanShow(r)).ToList();
		foreach (var rule in single.Where(r => Places.ContainsKey(r.Key) && r is LobbyRule<bool>)) {
			var place = Places[rule.Key];
			lines.Add(new Line(place.Section, place.Order, rule.Key + "|" + rule.Title, b => DrawTick(b, (LobbyRule<bool>)rule, null)));
		}
		foreach (var group in single.Where(r => !(Places.ContainsKey(r.Key) && r is LobbyRule<bool>)).GroupBy(r => (r.ModId, r.Section))) {
			var rules = group.ToList();
			var place = PlaceOf("", rules[0].Section, 500);
			// a mod's only tick is a line of its own; more than that opens in a window under the mod's name
			if (rules.Count == 1 && rules[0] is LobbyRule<bool> tick)
				lines.Add(new Line(place.Section, place.Order, tick.Key + "|" + tick.Title, b => DrawTick(b, tick, tick.ModName)));
			else
				lines.Add(new Line(place.Section, place.Order, group.Key + "|" + rules[0].ModName, b => DrawMod(b, group.Key.ModId + "|" + group.Key.Section, rules[0])));
		}

		foreach (var block in blocks) {
			var rows = block.Rows.Where(r => !r.IsHeader).ToList();
			if (rows.Count == 0) continue;
			var place = PlaceOf(block.Id, block.Section, 500);
			string text = block.Id + "|" + block.Title + "|" + string.Join(",", block.Rows.Select(r => IdOf(r) + ":" + r.Label));
			lines.Add(new Line(place.Section, place.Order, text, b => DrawBlock(b, block, rows, place)));
		}

		return lines.Select((line, i) => (line, i)).OrderBy(x => Array.IndexOf(Sections, x.line.Section)).ThenBy(x => x.line.Order).ThenBy(x => x.i)
			.Select(x => x.line).ToList();
	}

	private static Place PlaceOf(string key, string section, int order) {
		if (Places.TryGetValue(key, out var place)) return place;
		return new Place(Array.IndexOf(Sections, section) >= 0 ? section : LobbySections.Other, Math.Max(100, order));   // after our own
	}

	/// <summary>Which object a row is: a mod that made its block again (another language) has new rows with the same labels.</summary>
	private static int IdOf(SettingsRowHandle row) => row == null ? 0 : RuntimeHelpers.GetHashCode(row);

	// ------------------------------------------------------------------ the lines

	private static void DrawHeading(SettingsBlockHandle block, LobbyGroup heading, string label, LobbyRule<bool> on, bool opens, SettingsRowHandle own) {
		List<ILobbyRule> Others() => heading.Rules.Where(r => CanShow(r) && r != on).ToList();   // asked every time: a mod can add rules later
		Action open = !opens ? null : own != null ? own.Click : () => GroupWindow.Toggle(heading.Key, heading.Title, Others(), heading);
		var row = block.AddFeature(label, on?.Live, v => Set(on, v), Tx.T("rules.open"), open);
		if (row == null) return;
		var tip = Tip(row);
		Updaters.Add(() => {
			bool any = own != null || Others().Any(r => r.Visible);
			row.SetVisible(any || on?.Visible == true).SetButtonEnabled(any);
			if (on != null) row.SetValue(on.Live).SetEnabled(CanEdit(on) && (own != null || on.Visible));
			tip(on?.LockNote ?? heading.Description ?? on?.Description);
		});
	}

	private static void DrawTick(SettingsBlockHandle block, LobbyRule<bool> rule, string mod) {
		var row = block.AddFeature(rule.Title, rule.Live, v => Set(rule, v));
		if (row == null) return;
		var tip = Tip(row);
		Updaters.Add(() => {
			row.SetVisible(rule.Visible).SetValue(rule.Live).SetEnabled(CanEdit(rule));
			tip(rule.LockNote ?? (mod == null ? rule.Description : string.IsNullOrEmpty(rule.Description) ? mod : mod + ": " + rule.Description));
		});
	}

	/// <summary>A mod's rules without a heading, behind one button under the mod's name.</summary>
	private static void DrawMod(SettingsBlockHandle block, string key, ILobbyRule first) {
		List<ILobbyRule> Rules() => Core.Lobby.Rules.All.Where(r => r.Group == null && CanShow(r) && r.ModId == first.ModId && r.Section == first.Section).ToList();
		var row = block.AddFeature(first.ModName, null, null, Tx.T("rules.open"), () => GroupWindow.Toggle(key, first.ModName, Rules(), null));
		if (row != null) Updaters.Add(() => row.SetVisible(Rules().Any(r => r.Visible)));
	}

	/// <summary>A block a mod added to the lobby page itself: its rows, under its title when that says more than the row does.</summary>
	private static void DrawBlock(SettingsBlockHandle block, SettingsBlockHandle source, List<SettingsRowHandle> rows, Place place) {
		if (rows.Count == 1) {
			string tip = place.Tip != null ? Tx.T(place.Tip) : string.Equals(source.Title, rows[0].Label, StringComparison.OrdinalIgnoreCase) ? null : source.Title;
			if (rows[0].Tooltip == null && tip != null) rows[0].SetTooltip(tip);
			block.Adopt(rows[0]);
			return;
		}
		if (source.Title != null) block.AddSection(source.Title);
		foreach (var row in source.Rows.Skip(source.Title != null ? 1 : 0)) block.Adopt(row);
	}

	private static void Set(LobbyRule<bool> rule, bool value) {
		if (_refreshing) return;
		rule.TrySet(value);
		Refresh();   // snaps back when the change was refused
	}

	/// <summary>Sets a row's tooltip only when it is another text (rows are refreshed on every lobby event).</summary>
	private static Action<string> Tip(SettingsRowHandle row) {
		string shown = null;
		return text => {
			if (string.Equals(text, shown, StringComparison.Ordinal)) return;
			shown = text;
			row.SetTooltip(text);
		};
	}

	// ------------------------------------------------------------------ rules

	/// <summary>The rules the list and its windows have rows for: not text rules (data a mod's own window edits) nor rules a mod shows in its own window.</summary>
	private static bool CanShow(ILobbyRule rule) => !rule.HasOwnWindow && rule is LobbyRule<bool> or LobbyRule<int>;

	/// <summary>The host may change the rule now and no other mod decides it.</summary>
	internal static bool CanEdit(ILobbyRule rule) => rule.Editable && rule.LockNote == null;

	/// <summary>A heading's on/off switch: its first rule, when that is a tick with the heading's own title (or the heading's only rule).</summary>
	private static LobbyRule<bool> SwitchOf(LobbyGroup heading, List<ILobbyRule> rules) =>
		rules[0] is LobbyRule<bool> first && (rules.Count == 1 || string.Equals(first.Title?.Trim(), heading.Title?.Trim(), StringComparison.OrdinalIgnoreCase)) ? first : null;

	/// <summary>The line of a heading's only rule names the heading too, unless the titles are the same.</summary>
	private static string Label(ILobbyRule rule, LobbyGroup heading) =>
		string.Equals(rule.Title, heading.Title, StringComparison.OrdinalIgnoreCase) ? rule.Title : heading.Title + ": " + rule.Title;

	internal static void Subscribe(ILobbyRule rule) {
		// each rule keeps one subscription for the life of the game, even when the list is made again
		if (!Subscribed.Add(rule)) return;
		switch (rule) {
			case LobbyRule<bool> toggle: toggle.Changed += _ => Refresh(); break;
			case LobbyRule<int> number: number.Changed += _ => Refresh(); break;
			case LobbyRule<string> text: text.Changed += _ => Refresh(); break;   // a mod's data (e.g. Technology limits' pairs) can lock other rules
		}
	}

	internal static void Refresh() {
		if (_refreshing) return;
		_refreshing = true;
		try {
			foreach (var update in Updaters) {
				try { update(); }
				catch (Exception e) { Plugin.Log.LogWarning("could not update a lobby settings row: " + e.Message); }
			}
		}
		finally { _refreshing = false; }
		GroupWindow.Refresh();
	}
}
