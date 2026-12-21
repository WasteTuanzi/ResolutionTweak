using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using UnityEngine;

namespace Tuanzi.ResolutionTweak;

public sealed partial class ResolutionTweakPlugin
{
    private readonly List<ILHook> _inputDisplayHooks = new();

    // InputDisplay 2.3.1 stores Origin in Futile coordinates. Keep its own
    // hit tests, layout and drag offset, changing only the mouse reads.
    private void PatchInputDisplayCompatibility()
    {
        if (_inputDisplayHooks.Count > 0) return;
        var assembly = AppDomain.CurrentDomain.GetAssemblies()
            .FirstOrDefault(a => a.GetName().Name == "RWInputDisplay");
        if (assembly == null) return;

        try
        {
            foreach (var type in new[] { "InputGraphic", "InputButton", "InputAnalog" })
            {
                bool dragging = type == "InputGraphic";
                var method = assembly.GetType("RWInputDisplay.RWInputDisplay+" + type)?
                    .GetMethod(dragging ? "Update" : "get_IsMouseOver", BindingFlags.Instance | BindingFlags.Public);
                if (method == null) throw new MissingMethodException(type);
                _inputDisplayHooks.Add(new ILHook(method, il =>
                {
                    var reads = il.Instrs.Where(i => i.MatchCall<Input>("get_mousePosition")).ToArray();
                    if (reads.Length == 0) throw new MissingMethodException("Input.mousePosition in " + type);
                    Func<Vector3> mouse = dragging ? DragPosition : HoverPosition;
                    var replacement = il.Import(mouse.Method);
                    foreach (var read in reads) read.Operand = replacement;
                }));
            }
        }
        catch (Exception ex)
        {
            CleanupInputDisplay();
            Logger.LogWarning("InputDisplay mapping skipped: " + ex.Message);
        }
    }

    private static Vector3 HoverPosition() => Futile.mousePosition;

    private static Vector3 DragPosition()
    {
        if (Instance._geometry.HasLetterbox)
            return Instance._geometry.ClampDrag(Input.mousePosition, Futile.screen.pixelWidth, Futile.screen.pixelHeight);
        var mouse = Futile.mousePosition;
        return new Vector3(Mathf.Clamp(mouse.x, 0, Futile.screen.pixelWidth),
            Mathf.Clamp(mouse.y, 0, Futile.screen.pixelHeight), 0f);
    }

    private void CleanupInputDisplay()
    {
        foreach (var hook in _inputDisplayHooks) hook.Dispose();
        _inputDisplayHooks.Clear();
    }
}
