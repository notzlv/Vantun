using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace XrayUI.Services;

public enum ProxyChangeResult
{
    Applied, Restored, AlreadyConfigured, NoLease, Refused, ReviewRequired, NotificationFailed, RecordRetired
}

// Raw bytes preserve the win32 value kind, absence vs empty and unexpanded strings. No
// values (including the PAC URL or bypass list) may be written to the diagnostic log.
internal sealed record ProxyValue(int Kind, string B64)
{
    internal const int MaxBytes = 64 * 1024;
    internal static readonly ProxyValue Missing = new(-1, "");
    internal static ProxyValue Raw(int kind, ReadOnlySpan<byte> data)
    {
        if (kind < 0 || kind > 11 || data.Length > MaxBytes) throw new InvalidDataException();
        return new(kind, Convert.ToBase64String(data));
    }
    internal static ProxyValue Text(string v) => Raw(1, Encoding.Unicode.GetBytes(v + "\0"));
    internal static ProxyValue Dword(int v)
    {
        Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(b, v); return Raw(4,b);
    }
    public override string ToString() => "<proxy value>";
}

internal sealed record ProxyTuple(ProxyValue Enable, ProxyValue Server, ProxyValue Bypass,
    ProxyValue Pac, ProxyValue AutoDetect, ProxyValue Lan, ProxyValue LegacyLan)
{
    internal const string LocalBypass = "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;" +
        "172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;" +
        "172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;<local>";
    internal ProxyTuple Desired(int port)
    {
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return this with { Enable = ProxyValue.Dword(1), Server = ProxyValue.Text("127.0.0.1:" + port),
            Bypass = ProxyValue.Text(LocalBypass) };
    }
    internal bool SameGuards(ProxyTuple t) => Pac == t.Pac && AutoDetect == t.AutoDetect && Lan == t.Lan && LegacyLan == t.LegacyLan;
    public override string ToString() => "<proxy tuple>";
}

internal sealed record ProxyObservation(ProxyTuple Tuple, long RootRevision, long ConnectionRevision);

internal sealed record ProxyOwner(int Pid, long StartUtcTicks, int Session, Guid Nonce)
{
    internal static ProxyOwner Current()
    {
        using var p = Process.GetCurrentProcess();
        return new(p.Id, p.StartTime.ToUniversalTime().Ticks, p.SessionId, Guid.NewGuid());
    }
    // A reused PID is not the previous owner. Access denied is unknown, never proof of exit.
    internal static bool DefinitelyExited(ProxyOwner previous)
    {
        try
        {
            using var p = Process.GetProcessById(previous.Pid);
            return p.HasExited || p.StartTime.ToUniversalTime().Ticks != previous.StartUtcTicks;
        }
        catch (ArgumentException) { return true; } // no such PID
        catch (Exception) { return false; }
    }
    public override string ToString() => "<process/session owner>";
}
internal enum ProxyIssue { None, PreviousSession, StoreOrJournal, StateChanged, AfterNotification }
internal enum LeasePhase : byte { Prepared=1, Committed=2, Restoring=3, Diverged=4 }
internal sealed record ProxyLease(ProxyOwner Owner, LeasePhase Phase, ProxyTuple Before,
    ProxyTuple From, ProxyTuple Expected, long RootRevision, long ConnectionRevision)
{
    public override string ToString() => $"<proxy lease: {Phase}>";
}

internal interface IProxyLeaseJournal
{
    IDisposable Lock();
    // null means no file; corrupt/unreadable is an error, never equivalent to null.
    ProxyLease? Read();
    void Save(ProxyLease lease);
    void Remove();
}
internal interface IProxyTupleStore
{
    ProxyObservation Read();
    // All three managed fields compare-and-replace as one transaction; never write guards.
    // Implementations that cannot ensure an atomic commit must refuse.
    bool CompareReplace(ProxyObservation from, ProxyTuple to);
}

// One instance per process. A durable record is evidence for the live owner, NOT a grant
// of ownership to the next process. Stale/partial/conflicting evidence remains for review.
internal sealed class ProxyLeaseMachine(ProxyOwner owner, IProxyLeaseJournal journal, IProxyTupleStore store, Func<ProxyOwner,bool>? ownerExited = null)
{
    private readonly object gate = new();
    private ProxyLease? live;
    private bool blocked;
    internal ProxyIssue LastIssue { get; private set; }

    internal ProxyChangeResult Set(int port)
    {
        if (port is < 1 or > 65535) return ProxyChangeResult.Refused;
        lock (gate)
        {
            try
            {
                using var held = journal.Lock();
                var saved = journal.Read();
                // Do not inherit a previous session or guess its rollback. If the *entire*
                // old baseline is already present, the old journal is redundant. A normal
                // explicit connect can then acquire a fresh lease from a fresh observation.
                if (live == null && saved != null && saved.Owner != owner && ownerExited?.Invoke(saved.Owner) == true && store.Read().Tuple == saved.Before)
                {
                    journal.Remove();
                    saved = null;
                    blocked = false;
                }
                if (blocked) return ProxyChangeResult.ReviewRequired;
                if (saved != live || (saved != null && (saved.Owner != owner || saved.Phase != LeasePhase.Committed)))
                    return Block(saved != null && saved.Owner != owner ? ProxyIssue.PreviousSession : ProxyIssue.StoreOrJournal);
                var observation = store.Read();
                var current = observation.Tuple;
                if (saved != null && !Matches(saved, observation)) return Diverged(saved);
                ProxyTuple next = current.Desired(port);
                if (current == next) return saved == null ? ProxyChangeResult.Refused : ProxyChangeResult.AlreadyConfigured;
                var intent = new ProxyLease(owner, LeasePhase.Prepared, saved?.Before ?? current, current, next, observation.RootRevision, observation.ConnectionRevision);
                journal.Save(intent); // durable INTENT before any registry mutation
                if (!store.CompareReplace(observation,next)) return Diverged(intent);
                var actual=store.Read();
                if (actual.Tuple != next) return Diverged(intent);
                var commit = intent with { Phase=LeasePhase.Committed, RootRevision=actual.RootRevision, ConnectionRevision=actual.ConnectionRevision };
                journal.Save(commit);
                live = commit; LastIssue = ProxyIssue.None;
                return ProxyChangeResult.Applied;
            }
            catch (Exception) { return Block(); }
        }
    }

    internal ProxyChangeResult Clear()
    {
        lock (gate)
        {
            if (blocked) return ProxyChangeResult.ReviewRequired;
            if (live == null) return ProxyChangeResult.NoLease; // exit without acquisition must never touch registry or disk
            try
            {
                using var held = journal.Lock();
                var saved = journal.Read();
                if (saved != live || saved == null || saved.Owner != owner || saved.Phase != LeasePhase.Committed)
                    return Block();
                var observation=store.Read();
                if (!Matches(saved,observation)) return Diverged(saved);
                journal.Save(saved with { Phase=LeasePhase.Restoring, From=saved.Expected });
                if (!store.CompareReplace(observation,saved.Before)) return Diverged(saved);
                if (store.Read().Tuple != saved.Before) return Diverged(saved);
                journal.Remove();
                live = null;
                return ProxyChangeResult.Restored;
            }
            catch (Exception) { return Block(); }
        }
    }

    private bool CanRetire(ProxyLease lease) => lease.Owner == owner || ownerExited?.Invoke(lease.Owner) == true;
    private static bool ManualDisabled(ProxyTuple t) => t.Enable == ProxyValue.Missing || t.Enable == ProxyValue.Dword(0);

    // Explicit, confirmed maintenance while disconnected. Never write Windows settings
    // using an abandoned lease. A user-reviewed baseline retires app metadata only.
    internal ProxyChangeResult RepairReviewed()
    {
        lock (gate)
        {
            if (live != null && !blocked) return Clear();
            try
            {
                using var held = journal.Lock();
                var saved = journal.Read();
                if (saved == null)
                {
                    if (blocked && !ManualDisabled(store.Read().Tuple)) return ProxyChangeResult.ReviewRequired;
                    blocked = false;
                    return ProxyChangeResult.NoLease;
                }
                if (!CanRetire(saved)) return ProxyChangeResult.ReviewRequired;
                var current = store.Read().Tuple;
                if (current != saved.Before && !ManualDisabled(current)) return ProxyChangeResult.ReviewRequired;
                journal.Remove(); live = null; blocked = false; LastIssue = ProxyIssue.None;
                return ProxyChangeResult.RecordRetired;
            }
            catch (Exception) { return ProxyChangeResult.ReviewRequired; }
        }
    }

    // TUN does not need to own the Windows proxy. Clean only a demonstrably live lease.
    // After conflict/restart, make the same *read-only* decision in this and the next
    // process. An active/unknown old proxy must be shown to the user, not overwritten.
    internal ProxyChangeResult PrepareForTun()
    {
        lock (gate)
        {
            if (live != null && !blocked) return Clear();
            try
            {
                using var held = journal.Lock();
                var saved = journal.Read();
                if (saved == null && !blocked) return ProxyChangeResult.NoLease;
                var current = store.Read().Tuple;
                if (ManualDisabled(current) || (saved != null && current == saved.Before))
                    return ProxyChangeResult.NoLease;
            }
            catch (Exception) { LastIssue = ProxyIssue.StoreOrJournal; return ProxyChangeResult.ReviewRequired; }
            if (LastIssue == ProxyIssue.None) LastIssue = ProxyIssue.PreviousSession;
            return ProxyChangeResult.ReviewRequired;
        }
    }

    // WinINet can itself rewrite per-connection metadata while processing a notification.
    // Do not learn a new tuple or adopt a new revision here: uncertain means no auto-restore.
    internal ProxyChangeResult ConfirmApplied()
    {
        lock (gate)
        {
            if (blocked || live == null) return ProxyChangeResult.ReviewRequired;
            try
            {
                using var held=journal.Lock();
                if(journal.Read()!=live) return Block();
                return Matches(live,store.Read()) ? ProxyChangeResult.Applied : Diverged(live, ProxyIssue.AfterNotification);
            }
            catch(Exception) {return Block();}
        }
    }


    private static bool Matches(ProxyLease lease,ProxyObservation observation) =>
        lease.Expected == observation.Tuple && lease.RootRevision == observation.RootRevision &&
        lease.ConnectionRevision == observation.ConnectionRevision;

    private ProxyChangeResult Diverged(ProxyLease lease, ProxyIssue issue=ProxyIssue.StateChanged)
    {
        LastIssue = issue;
        blocked = true;
        live = null;
        journal.Save(lease with { Phase=LeasePhase.Diverged }); // prevent later same-address ABA after observed conflict
        return ProxyChangeResult.ReviewRequired;
    }
    private ProxyChangeResult Block(ProxyIssue issue=ProxyIssue.StoreOrJournal)
    {
        LastIssue = issue;
        blocked = true;
        live = null;
        return ProxyChangeResult.ReviewRequired;
    }
}
