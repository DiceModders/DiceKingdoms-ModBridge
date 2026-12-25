using System;
using System.Collections.Generic;
using DiceModders.UiKit;
using DiceModders.UiKit.Custom;
using UnityEngine;
using Core = DiceModders.ModCore.ModCore;   // the class and its namespace share a name

namespace DiceModders.ModBridge;

/// <summary>
/// The Presets window (first line of <see cref="LobbyPanel"/>): every lobby rule and the game's own match settings saved under a name, loaded,
/// deleted, copied to the clipboard as a code and pasted back (ModCore's <c>Lobby.Presets</c>, code "DKP1:..."), and a tick that puts the last hosted
/// match's settings back when the local player opens a new lobby. Saving and exporting work for everybody (they read the host's values); loading
/// and importing only for the host while the lobby is open.
/// </summary>
internal static class PresetsWindow {
	private static UiScope _scope;
	private static UiWindow _win;
	private static UiDropdown _list;
	private static UiButton _load, _delete, _import;
	private static UiText _status;
	private static List<string> _names = new();
	private static int _pick;
	private static string _name = "";

	internal static void Install(UiScope scope) {
		_scope = scope;
		Core.Lobby.Presets.Changed += RefreshList;
		Core.Lobby.Changed += Refresh;
		Core.Match.Started += () => _win?.Close();
		Core.Match.Ended += Refresh;
		Core.Texts.LanguageChanged += () => { if (_win != null) { _win.Close(); Open(); } };
	}

	internal static void Toggle() { if (_win != null) _win.Close(); else Open(); }

	private static void Open() {
		_names = new List<string>(Core.Lobby.Presets.Names());
		_pick = Math.Clamp(_pick, 0, Math.Max(0, _names.Count - 1));
		_win = _scope?.Custom.Window(w => {
			w.Title(Tx.T("presets.block")).Size(560f, 380f).Position(120f, 60f).Draggable().Closable();
			w.OnClose(() => { _win = null; _list = null; _load = _delete = _import = null; _status = null; });
			w.Body.Spacing(8f);
			w.Body.Paragraph(Tx.T("presets.help"));
			w.Body.Row(r => {
				r.Spacing(6f);
				_list = r.Dropdown(Options(), _pick, i => _pick = i)?.FillWidth();
				_load = r.Button(Tx.T("presets.load"), Load)?.FixedW(140f);
				_delete = r.Button(Tx.T("presets.delete"), Delete)?.FixedW(140f);
			})?.Height(36f);
			w.Body.Row(r => {
				r.Spacing(6f);
				r.Input(_name, v => _name = v ?? "", Tx.T("presets.namePlaceholder"))?.FillWidth();
				r.Button(Tx.T("presets.save"), Save)?.FixedW(140f);
			})?.Height(36f);
			w.Body.Row(r => {
				r.Spacing(6f);
				r.Button(Tx.T("presets.export"), Export)?.FillWidth();
				_import = r.Button(Tx.T("presets.import"), Import)?.FillWidth();
			})?.Height(36f);
			w.Body.Toggle(Tx.T("presets.restore"), Core.Lobby.Presets.RestoreLast, v => Core.Lobby.Presets.RestoreLast = v);
			_status = w.Body.Paragraph("");
		});
		Refresh();
	}

	private static List<string> Options() => _names.Count > 0 ? new List<string>(_names) : new List<string> { Tx.T("presets.none") };

	private static void RefreshList() {
		string keep = Picked;
		_names = new List<string>(Core.Lobby.Presets.Names());
		int at = keep != null ? _names.IndexOf(keep) : -1;
		_pick = at >= 0 ? at : Math.Clamp(_pick, 0, Math.Max(0, _names.Count - 1));
		ShowList();
	}

	private static void ShowList() {
		_list?.Options(Options());
		_list?.Set(_pick);
		Refresh();
	}

	private static void Refresh() {
		if (_win == null) return;
		bool apply = Core.Lobby.Presets.CanApply, any = _names.Count > 0;
		_list?.Interactable(any);
		_load?.Interactable(any && apply);
		_delete?.Interactable(any);
		_import?.Interactable(apply);
		if (!apply) Status(Tx.T("presets.hostOnly"));
		else if (_status != null && _status.Value == Tx.T("presets.hostOnly")) Status("");
	}

	private static void Status(string text) { if (_status != null) _status.Value = text ?? ""; }

	private static string Picked => _pick >= 0 && _pick < _names.Count ? _names[_pick] : null;

	// ------------------------------------------------------------------ actions

	private static void Load() {
		string name = Picked;
		if (name == null) return;
		int n = Core.Lobby.Presets.Load(name);
		Status(n >= 0 ? Tx.T("presets.loaded", name, n) : Tx.T("presets.failed"));
	}

	private static void Delete() {
		string name = Picked;
		if (name == null) return;
		Status(Core.Lobby.Presets.Delete(name) ? Tx.T("presets.deleted", name) : Tx.T("presets.failed"));
	}

	private static void Save() {
		string saved = Core.Lobby.Presets.Save(_name);   // its Changed event refills the list
		if (saved == null) { Status(Tx.T("presets.badName")); return; }
		int at = _names.IndexOf(saved);
		if (at >= 0) { _pick = at; ShowList(); }
		Status(Tx.T("presets.saved", saved));
	}

	private static void Export() {
		try {
			GUIUtility.systemCopyBuffer = Core.Lobby.Presets.Export();
			Status(Tx.T("presets.exported"));
		}
		catch (Exception e) { Plugin.Log.LogWarning("presets: export failed: " + e.Message); Status(Tx.T("presets.failed")); }
	}

	private static void Import() {
		string code;
		try { code = GUIUtility.systemCopyBuffer; }
		catch (Exception e) { Plugin.Log.LogWarning("presets: clipboard: " + e.Message); code = null; }
		if (Core.Lobby.Presets.Read(code) == null) { Status(Tx.T("presets.noCode")); return; }
		int n = Core.Lobby.Presets.Import(code);
		Status(n >= 0 ? Tx.T("presets.imported", n) : Tx.T("presets.failed"));
	}
}
