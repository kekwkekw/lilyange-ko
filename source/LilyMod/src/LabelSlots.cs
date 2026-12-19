using UnityEngine;

namespace LilyMod;

// A binding belongs to one live display component and one population of the owner's cell.
// Row keys are game content IDs, skill levels or list positions, never account identifiers.
internal static class LabelSlots
{
    internal sealed record Stamp(Component Label,Component Owner,Slot Slot,int Row,int Level,long Serial);
    static readonly Dictionary<int,Stamp> rows=new();
    static long serial;
    internal static Stamp Get(Component label)
    {
        if (!rows.TryGetValue(label.GetInstanceID(),out var row)) return null;
        return row.Label!=null && row.Owner!=null && row.Label==label ? row : null;
    }
    internal static void Bind(Component owner,Component label,Slot slot,int row=0,int level=0)
    {
        if (owner==null || label==null) return;
        var prior=Get(label);
        if (prior!=null && prior.Owner==owner && prior.Row==row && prior.Level==level && prior.Slot==slot) return;
        rows[label.GetInstanceID()]=new(label,owner,slot,row,level,++serial);
    }
    internal static void Clear()=>rows.Clear();
    internal static void Prune()
    {
        foreach(var p in rows.ToArray())
            if(p.Value.Label==null || p.Value.Owner==null) rows.Remove(p.Key);
    }
}
