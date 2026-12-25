using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DiceModders.ModCore;
using DiceModders.UiKit;
using DiceModders.UiKit.Custom;
using UnityEngine;
using Core = DiceModders.ModCore.ModCore;   // the class and its namespace share a name

namespace DiceModders.ModBridge;

/// <summary>
/// A heading's rules (or a mod's rules without a heading) in their own window, opened with [Open] on their line of the lobby list
/// (<see cref="LobbyPanel"/>); the heading's on/off tick stays in the list. Ticks, drop-downs, and numbers with - / + and "Default", each with its
/// description. The host edits; everybody else sees the host's values. Made once when opened; afterwards only values, who may edit and which rows
/// show are updated (<see cref="Refresh"/>, called from the list's own refresh), so no control is rebuilt from inside its own click.
/// </summary>
internal static class GroupWindow {
	private static readonly Color Changed = new(1f, 0.82f, 0.45f, 1f);
	private static readonly Color Normal = new(0.97f, 0.94f, 0.89f, 1f);
	private static readonly Color Dim = new(0.80f, 0.76f, 0.70f, 1f);
	private static readonly Color Warning = new(1f, 0.55f, 0.4f, 1f);

	private static UiScope _scope;
	private static UiWindow _win;
	private static string _key;
	private static readonly List<Action> Refreshers = new();
	private static bool _refreshing;

	internal static void Install(UiScope scope) {
		_scope = scope;
		Core.Match.Started += Close;   // the rules are fixed for the match from here: the window would show values nobody can change
	}

	internal static void Toggle(string key, string title, List<ILobbyRule> rules, LobbyGroup heading) {
		bool same = _win != null && _key == key;
		Close();
		if (!same) Open(key, title, rules, heading);
	}

	internal static void Close() => _win?.Close();

	private static void Open(string key, string title, List<ILobbyRule> rules, LobbyGroup heading) {
		if (rules.Count == 0 || _scope == null) return;
		Refreshers.Clear();   // a window whose build failed never ran OnClose: its rows must not stay
		_key = key;
		_win = _scope.Custom.Window(w => {
			w.Title(title).Size(560f, Mathf.Min(780f, 150f + rules.Count * 78f)).Position(120f, 60f).Draggable().Closable();
			w.OnClose(() => { _win = null; _key = null; Refreshers.Clear(); });
			w.Body.Spacing(4f);
			var status = w.Body.Paragraph("");
			Refreshers.Add(() => {
				if (status == null) return;
				status.Value = !rules.Any(r => r.Visible) ? Tx.T("rules.nothingNow") : rules.Any(r => r.Editable) ? "" : Tx.T("rules.hostOnly");
			});
			w.Body.Scroll(c => {
				c.Spacing(4f);
				foreach (var rule in rules) Add(c, rule, Label(rule, heading));
			})?.FillWidth().FillHeight();
		});
		if (_win == null) { _key = null; Refreshers.Clear(); return; }
		Refresh();
	}

	/// <summary>The rule's title (the window's title names the heading); where the rules of several mods mix under one heading, also its mod.</summary>
	private static string Label(ILobbyRule rule, LobbyGroup heading) =>
		heading == null || heading.Rules.All(r => r.ModId == rule.ModId) ? rule.Title : rule.Title + " (" + rule.ModName + ")";

	private static void Add(UiContainer c, ILobbyRule rule, string label) {
		var parts = new List<UiElement>();
		switch (rule) {
			case LobbyRule<bool> toggle: {
				var t = c.Toggle(label, toggle.Live, v => { if (_refreshing) return; toggle.TrySet(v); LobbyPanel.Refresh(); });   // snaps back when refused
				parts.Add(t);
				Refreshers.Add(() => t?.Set(toggle.Live).Interactable(LobbyPanel.CanEdit(toggle)));
				break;
			}
			case LobbyRule<int> choice when choice.Choices != null: {
				UiDropdown d = null;
				parts.Add(c.Row(r => {
					r.Spacing(6f);
					r.Text(label)?.FillWidth();
					d = r.Dropdown(choice.Choices, choice.Live, i => { if (_refreshing) return; choice.TrySet(i); LobbyPanel.Refresh(); })?.FixedW(220f);
				})?.Height(34f));
				Refreshers.Add(() => d?.Set(choice.Live).Interactable(LobbyPanel.CanEdit(choice)));
				break;
			}
			case LobbyRule<int> number: {
				UiText value = null;
				var edits = new List<UiButton>();
				parts.Add(c.Row(r => {
					r.Spacing(4f);
					r.Text(label)?.FillWidth();
					edits.Add(r.Button("-", () => Step(number, -number.Step))?.FixedW(36f));
					value = r.Text("")?.FixedW(70f);
					edits.Add(r.Button("+", () => Step(number, number.Step))?.FixedW(36f));
					edits.Add(r.Button(Tx.T("rules.default"), () => { number.TrySet(number.Default); LobbyPanel.Refresh(); })?.FixedW(110f));
				})?.Height(32f));
				Refreshers.Add(() => {
					if (value != null) {
						value.Value = number.Live.ToString(CultureInfo.InvariantCulture);
						value.Color(number.Live == number.Default ? Normal : Changed);
					}
					foreach (var b in edits) b?.Interactable(LobbyPanel.CanEdit(number));
					if (value != null && number.LockNote != null) value.Color(Dim);
				});
				break;
			}
			default:
				return;
		}
		// the description line; while another mod decides the rule (its LockNote) the line says so instead, in the warning colour
		var line = c.Paragraph(rule.Description ?? "")?.Size(16f).Color(Dim);
		if (line != null) {
			string shown = null;
			Refreshers.Add(() => {
				string note = rule.LockNote, text = note ?? rule.Description ?? "";
				if (!string.Equals(text, shown, StringComparison.Ordinal)) { shown = text; line.Value = text; line.Color(note != null ? Warning : Dim); }
				bool show = rule.Visible && text.Length > 0;
				if (line.Root != null && line.Root.gameObject.activeSelf != show) line.Root.gameObject.SetActive(show);
			});
		}
		LobbyPanel.Subscribe(rule);   // a change from the host redraws the window
		Refreshers.Add(() => {
			foreach (var p in parts)
				if (p?.Root != null && p.Root.gameObject.activeSelf != rule.Visible) p.Root.gameObject.SetActive(rule.Visible);
		});
	}

	private static void Step(LobbyRule<int> rule, int delta) {
		int next = Math.Clamp(rule.Live + delta, rule.Min, rule.Max);
		if (next != rule.Live) rule.TrySet(next);
		LobbyPanel.Refresh();
	}

	internal static void Refresh() {
		if (_win == null || _refreshing) return;
		_refreshing = true;
		try {
			foreach (var r in Refreshers) {
				try { r(); }
				catch (Exception e) { Plugin.Log.LogWarning("could not update a lobby rules window row: " + e.Message); }
			}
		}
		finally { _refreshing = false; }
	}
}
