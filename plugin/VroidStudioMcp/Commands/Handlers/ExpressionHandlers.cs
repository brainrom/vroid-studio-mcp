using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using static VroidStudioMcp.Interop;
using static VroidStudioMcp.VroidState;

namespace VroidStudioMcp;

/// <summary>
/// Expression Editor access. The "Expression Editor" tab of the Face section is only an entry
/// button in the category tree; selecting it puts FaceEditor.ViewModel into expression mode, whose
/// data is FaceEditor.ViewModel.ExpressionParameterCategories -> ParameterParts -> Parameters
/// (see docs/internal-api.md §7).
/// </summary>
public static class ExpressionHandlers
{
    private const string Tab = "Expression Editor";

    internal static object FaceVm() => _editRootVm != null ? Get(_editRootVm, "FaceEditor") : null;

    /// <summary>Select the hidden Expression Editor tab of the Face selector (bypasses FindTab's mask).</summary>
    internal static IEnumerator EnterExpressionMode()
    {
        yield return CommandUtil.EnterSection("FaceEditor");
        var selector = Categories.FindSelectorByShort("FaceEditor.PresetsSelectorViewModel");
        object tab = null;
        foreach (var c in Enumerate(Get(Get(selector, "Categories"), "Children")))
            if ((Get(c, "Name") as string) == Tab) { tab = c; break; }
        if (tab == null) yield break;
        Signals.Arm();
        Invoke(selector, "set_SelectedCategory", tab);
        yield return CommandUtil.WaitUntil(() => Get(FaceVm(), "ExpressionParameterCategories") != null, 5f);
        yield return CommandUtil.Pause(0.5f);
    }

    // ------------------------------------------------------------------ public commands
    internal static object EngineModel() => Get(FaceVm(), "_engine") ?? _engineModel;

    // VRM-style aliases -> the editor's display names (case-insensitive). The editor also accepts its
    // own display names (Neutral, Smiling, Sad, Angry, Happy, Surprised, Closed, Right Closed,
    // Left Closed, A, I, U, E, O) and the last segment of the synthesized key (Fun, Joy, Sorrow, ...).
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["joy"] = "Happy", ["fun"] = "Smiling", ["smile"] = "Smiling", ["sorrow"] = "Sad",
        ["blink"] = "Closed", ["close"] = "Closed", ["blink_r"] = "Right Closed", ["blinkright"] = "Right Closed",
        ["blink_l"] = "Left Closed", ["blinkleft"] = "Left Closed", ["aa"] = "A", ["ih"] = "I", ["ou"] = "U",
        ["ee"] = "E", ["oh"] = "O",
    };

    internal static List<object> ExpressionVms(object fe) => Items(Get(fe, "ExpressionParameterCategories"));

    internal static object FindExpression(object fe, string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var target = Aliases.TryGetValue(name, out var a) ? a : name;
        foreach (var vm in ExpressionVms(fe))
        {
            var dn = Get(vm, "TranslatedDisplayName") as string;
            var key = Get(vm, "SynthesizedCompatKey") as string ?? "";
            var last = key.Contains('.') ? key.Substring(key.LastIndexOf('.') + 1) : key;
            if (string.Equals(dn, target, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(last, target, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(key, target, StringComparison.OrdinalIgnoreCase)) return vm;
        }
        return null;
    }

    private static string ExprName(object vm) => Get(vm, "TranslatedDisplayName") as string;

    /// <summary>(part name, ExpressionParameter model) for every slider of an expression.</summary>
    internal static List<(string part, object prm)> Params(object vm)
    {
        var res = new List<(string, object)>();
        foreach (var part in Items(Get(Get(vm, "_model"), "ParameterParts")))
        {
            var pn = Get(part, "TranslatedDisplayName") as string;
            foreach (var prm in Items(Get(part, "Parameters"))) res.Add((pn, prm));
        }
        return res;
    }

    private static float ReadValue(object prm, object engine)
    {
        try { return Invoke(prm, "GetValue", engine) is float f ? f : float.NaN; } catch { return float.NaN; }
    }

    private static object ParamInfo(string part, object prm, object engine)
    {
        var v = ReadValue(prm, engine);
        return new Dictionary<string, object>
        {
            ["part"] = part,
            ["name"] = Get(prm, "TranslatedDisplayName"),
            ["path"] = part + "/" + Get(prm, "TranslatedDisplayName"),
            ["key"] = Get(prm, "PhysicalKey"),
            ["value"] = float.IsNaN(v) ? null : (object)Math.Round(v, 3),
            ["min"] = Get(prm, "MinValue"),
            ["max"] = Get(prm, "MaxValue"),
        };
    }

    /// <summary>expressions [expression] [all]: without an argument, list the editor's expressions with
    /// the sliders currently set (non-zero); with an expression, every slider of it (all parts).</summary>
    public static IEnumerator List(CommandDispatcher.Context ctx)
    {
        var which = CommandUtil.Arg(ctx, 0);
        yield return EnterExpressionMode();
        var fe = FaceVm();
        var engine = EngineModel();
        if (fe == null || engine == null) { ctx.Error = "expression editor unavailable (no model open?)"; yield break; }
        if (!string.IsNullOrEmpty(which))
        {
            var vm = FindExpression(fe, which);
            if (vm == null) { ctx.Error = $"no expression '{which}' (see expressions)"; yield break; }
            ctx.Result = new Dictionary<string, object>
            {
                ["expression"] = ExprName(vm),
                ["key"] = Get(vm, "SynthesizedCompatKey"),
                ["parameters"] = Params(vm).Select(p => ParamInfo(p.part, p.prm, engine)).ToList(),
            };
            yield break;
        }
        var list = new List<object>();
        foreach (var vm in ExpressionVms(fe))
        {
            var ps = Params(vm);
            var active = ps.Select(p => (p, v: ReadValue(p.prm, engine))).Where(x => !float.IsNaN(x.v) && Math.Abs(x.v) > 1e-3)
                .Select(x => new Dictionary<string, object> { ["path"] = x.p.part + "/" + Get(x.p.prm, "TranslatedDisplayName"), ["value"] = Math.Round(x.v, 3) })
                .ToList<object>();
            list.Add(new Dictionary<string, object>
            {
                ["name"] = ExprName(vm),
                ["key"] = Get(vm, "SynthesizedCompatKey"),
                ["parameters"] = ps.Count,
                ["active"] = active,
            });
        }
        ctx.Result = list;
    }

    /// <summary>expression_show &lt;expression|off&gt;: preview an expression on the model (for screenshots).</summary>
    public static IEnumerator Show(CommandDispatcher.Context ctx)
    {
        var which = CommandUtil.Arg(ctx, 0);
        if (string.IsNullOrEmpty(which)) { ctx.Error = "usage: expression_show <expression|off>"; yield break; }
        yield return EnterExpressionMode();
        var fe = FaceVm();
        var vm = FindExpression(fe, string.Equals(which, "off", StringComparison.OrdinalIgnoreCase) ? "Neutral" : which);
        if (vm == null) { ctx.Error = $"no expression '{which}' (see expressions)"; yield break; }
        Signals.Arm();
        Invoke(fe, "set_SelectedExpressionParameterCategory", vm);
        try { Invoke(fe, "UpdateExpression"); } catch { }
        yield return CommandUtil.Pause(0.6f);
        ctx.Result = ExprName(vm);
    }

    /// <summary>expression_set &lt;expression&gt; &lt;parameter&gt; &lt;value&gt;: set one slider of an
    /// expression (parameter = "Part/Name", its name, or its blend-shape key, e.g. Fcl_BRW_Fun).</summary>
    public static IEnumerator Set(CommandDispatcher.Context ctx)
    {
        var which = CommandUtil.Arg(ctx, 0); var sel = CommandUtil.Arg(ctx, 1); var raw = CommandUtil.Arg(ctx, 2);
        if (which == null || sel == null || raw == null) { ctx.Error = "usage: expression_set <expression> <parameter> <value>"; yield break; }
        if (!ParamCodec.TryParseFinite(raw, out var f)) { ctx.Error = "value must be a finite float"; yield break; }
        yield return EnterExpressionMode();
        var fe = FaceVm(); var engine = EngineModel();
        var vm = FindExpression(fe, which);
        if (vm == null) { ctx.Error = $"no expression '{which}' (see expressions)"; yield break; }
        var matches = Params(vm).Where(p =>
            string.Equals(p.part + "/" + Get(p.prm, "TranslatedDisplayName"), sel, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Get(p.prm, "TranslatedDisplayName") as string, sel, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Get(p.prm, "PhysicalKey") as string, sel, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) { ctx.Error = $"no parameter '{sel}' in '{ExprName(vm)}' (see expressions {ExprName(vm)})"; yield break; }
        if (matches.Count > 1) { ctx.Error = $"ambiguous parameter '{sel}' ({matches.Count} matches): use 'Part/Name'"; yield break; }
        var (part, prm) = matches[0];
        bool clamped = false;
        if (Get(prm, "MinValue") is float mn && Get(prm, "MaxValue") is float mx && mx > mn)
        {
            if (f < mn) { f = mn; clamped = true; } else if (f > mx) { f = mx; clamped = true; }
        }
        Signals.Arm();
        Invoke(fe, "set_SelectedExpressionParameterCategory", vm);
        Invoke(prm, "SetValue", engine, f);
        try { Invoke(fe, "UpdateExpression"); } catch { }
        yield return CommandUtil.Pause(0.4f);
        var res = (Dictionary<string, object>)ParamInfo(part, prm, engine);
        res["expression"] = ExprName(vm);
        if (clamped) res["clamped"] = true;
        ctx.Result = res;
    }

    // ------------------------------------------------------------------ helpers
    /// <summary>Enumerate any Il2Cpp sequence, including lazy LINQ iterators (WhereSelectListIterator)
    /// that the generic Enumerate helper may not unwrap: fall back to GetEnumerator/MoveNext/Current.</summary>
    internal static List<object> Items(object seq)
    {
        var list = new List<object>();
        if (seq == null) return list;
        try { foreach (var x in Enumerate(seq)) list.Add(x); } catch { }
        if (list.Count > 0) return list;
        // lazy LINQ iterators (WhereSelectListIterator) expose ToArray/ToList: materialise first
        try
        {
            var arr = Invoke(seq, "ToArray");
            if (arr != null) foreach (var x in Enumerate(arr)) list.Add(x);
        }
        catch { }
        if (list.Count > 0) return list;
        try
        {
            var en = Invoke(seq, "GetEnumerator");
            for (int guard = 0; en != null && guard < 2000; guard++)
            {
                if (!(Invoke(en, "MoveNext") is bool more) || !more) break;
                list.Add(Get(en, "Current"));
            }
        }
        catch { }
        return list;
    }
}
