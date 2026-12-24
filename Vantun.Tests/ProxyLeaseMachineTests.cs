using XrayUI.Services;

namespace XrayUI.Tests;

public sealed class ProxyLeaseMachineTests
{
    private static readonly ProxyOwner Owner = new(11, 444, 1, Guid.Parse("966c387b-5111-46e3-ad94-1225d5fd671e"));
    private static readonly ProxyTuple Initial = new(ProxyValue.Dword(0), ProxyValue.Text("old-proxy.invalid:82"),
        ProxyValue.Missing, ProxyValue.Text("https://example.invalid/fake.pac"), ProxyValue.Dword(1),
        ProxyValue.Raw(3,[1,2,3]),ProxyValue.Raw(3,[5,7]));
    private sealed class LockHandle : IDisposable { public void Dispose() {} }
    private sealed class Journal : IProxyLeaseJournal
    {
        public ProxyLease? Data;
        internal LeasePhase? FailPhase;
        internal bool FailRemove,Unreadable;
        internal List<LeasePhase> Writes = [];
        internal int Locks;
        public IDisposable Lock(){Locks++;return new LockHandle();}
        public ProxyLease? Read()=>Unreadable?throw new InvalidDataException():Data;
        public void Save(ProxyLease v)
        {
            Writes.Add(v.Phase);
            if(FailPhase==v.Phase)throw new IOException("synthetic disk failure");
            Data=v;
        }
        public void Remove(){if(FailRemove)throw new IOException();Data=null;}
    }
    private sealed class FakeStore(ProxyTuple initial,Journal journal) : IProxyTupleStore
    {
        public ProxyObservation State = new(initial,20,38);
        internal Action? Interpose;
        internal bool FailBeforeCommit;
        internal int Changes,Reads;
        public ProxyObservation Read(){Reads++;return State;}
        public bool CompareReplace(ProxyObservation from,ProxyTuple to)
        {
            Assert.True(journal.Data?.Phase is LeasePhase.Prepared or LeasePhase.Restoring); // write ahead
            Assert.True(from.Tuple.SameGuards(to));
            Interpose?.Invoke();
            if(from!=State)return false;
            if(FailBeforeCommit)throw new IOException("synthetic KTM failure");
            Changes++; State=new(to,State.RootRevision+1,State.ConnectionRevision);
            return true;
        }
        internal void External(ProxyTuple v)=>State=new(v,State.RootRevision+1,State.ConnectionRevision+1);
    }

    private static (ProxyLeaseMachine machine,FakeStore store,Journal journal) Harness(ProxyTuple? state=null)
    {
        var j=new Journal();var s=new FakeStore(state??Initial,j);
        return (new ProxyLeaseMachine(Owner,j,s),s,j);
    }

    [Fact] public void ClearWithoutAcquisitionDoesNotTouchRegistryOrJournal()
    {
        var (m,s,j)=Harness();Assert.Equal(ProxyChangeResult.NoLease,m.Clear());
        Assert.Equal(0,s.Reads);Assert.Equal(0,s.Changes);Assert.Equal(0,j.Locks);
    }
    [Fact] public void RepeatSetPreservesOriginalFieldsAndExactKinds()
    {
        var tuple=Initial with { Enable=ProxyValue.Missing, Server=ProxyValue.Raw(2,[37,0,65,0,37,0,0,0]), Bypass=ProxyValue.Text("") };
        var (m,s,j)=Harness(tuple);
        Assert.Equal(ProxyChangeResult.Applied,m.Set(18000));Assert.Equal(ProxyChangeResult.Applied,m.Set(18001));
        Assert.Equal(tuple,j.Data!.Before); Assert.Equal(tuple.Desired(18000),j.Data.From);
        Assert.Equal(tuple.Desired(18001),s.State.Tuple);
        Assert.Equal(ProxyChangeResult.Restored,m.Clear());Assert.Equal(tuple,s.State.Tuple);Assert.Null(j.Data);
        Assert.Equal(ProxyChangeResult.NoLease,m.Clear());
        Assert.Equal(new[]{LeasePhase.Prepared,LeasePhase.Committed,LeasePhase.Prepared,LeasePhase.Committed,LeasePhase.Restoring}, j.Writes);
    }
    [Fact] public void AlreadyMatchingUnownedTupleNeverAdopted()
    {
        var (m,s,j)=Harness(Initial.Desired(1337));
        Assert.Equal(ProxyChangeResult.Refused,m.Set(1337));
        Assert.Equal(ProxyChangeResult.NoLease,m.Clear());Assert.Equal(0,s.Changes);Assert.Null(j.Data);
    }
    [Theory]
    [InlineData(0)][InlineData(1)][InlineData(2)][InlineData(3)][InlineData(4)][InlineData(5)][InlineData(6)]
    public void AnyForeignFieldChangePreventsRestoreAndFutureReacquisition(int field)
    {
        var (m,s,j)=Harness();
        m.Set(12000);var expected=s.State.Tuple;
        var changed=field switch {
            0=>expected with {Enable=ProxyValue.Dword(0)},1=>expected with {Server=ProxyValue.Text("other.invalid:123")},
            2=>expected with {Bypass=ProxyValue.Raw(2,[0,0])},3=>expected with {Pac=ProxyValue.Missing},
            4=>expected with {AutoDetect=ProxyValue.Dword(0)},5=>expected with {Lan=ProxyValue.Raw(3,[9])},
            _=>expected with {LegacyLan=ProxyValue.Missing}};
        s.External(changed);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());Assert.Equal(changed,s.State.Tuple);
        Assert.Equal(LeasePhase.Diverged,j.Data!.Phase);
        s.External(expected); Assert.Equal(ProxyChangeResult.ReviewRequired,m.Set(12001));Assert.Equal(1,s.Changes);
    }
    [Fact] public void SameTupleAfterForeignRewriteCannotRestoreWhenRevisionChanges()
    {
        var (m,s,j)=Harness();m.Set(18001);s.External(s.State.Tuple);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());Assert.Equal(1,s.Changes);
    }
    [Fact] public void WriterWinsRaceBetweenSnapshotAndTransaction()
    {
        var (m,s,j)=Harness();m.Set(18001);var foreign=Initial with{Server=ProxyValue.Text("foreign.invalid:81")};
        s.Interpose=()=>s.External(foreign);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Set(18002));Assert.Equal(foreign,s.State.Tuple);
    }
    [Fact] public void RefusalOrPartialFailureNeverTriggersSpeculativeRollback()
    {
        var (m,s,j)=Harness();s.FailBeforeCommit=true;
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Set(18000));Assert.Equal(Initial,s.State.Tuple);
        Assert.Equal(LeasePhase.Prepared,j.Data!.Phase);Assert.Equal(0,s.Changes);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void DiskFailureBeforeOrAfterRegistryCommitStaysUnconfirmed(bool after)
    {
        var (m,s,j)=Harness();j.FailPhase=after?LeasePhase.Committed:LeasePhase.Prepared;
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Set(18000));Assert.Equal(after?1:0,s.Changes);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());
    }
    [Theory][InlineData(0)][InlineData(1)][InlineData(2)][InlineData(3)]
    public void ProcessRestartPidReuseOtherSessionAndNonceDoNotInheritLease(int which)
    {
        var (m,s,j)=Harness();m.Set(18001);
        var other=which switch {0=>Owner with {Pid=22},1=>Owner with {StartUtcTicks=445},
            2=>Owner with {Session=2},_=>Owner with{Nonce=Guid.NewGuid()}};
        var n=new ProxyLeaseMachine(other,j,s);
        Assert.Equal(ProxyChangeResult.NoLease,n.Clear());
        Assert.Equal(ProxyChangeResult.ReviewRequired,n.Set(18002));Assert.Equal(1,s.Changes);
        Assert.Equal(Owner,j.Data!.Owner);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void MissingOrCorruptJournalWhileLiveDoesNotRestore(bool corrupt)
    {
        var (m,s,j)=Harness();m.Set(18000);
        if(corrupt)j.Unreadable=true;else j.Data=null;
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());Assert.Equal(1,s.Changes);
    }
    [Fact] public void CannotMarkRestoredWhenJournalCannotBeRetired()
    {
        var (m,s,j)=Harness();m.Set(18000);j.FailRemove=true;
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());Assert.Equal(Initial,s.State.Tuple);
        Assert.Equal(LeasePhase.Restoring,j.Data!.Phase);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());Assert.Equal(2,s.Changes);
    }

    [Fact] public void SimulatedPartialTupleAfterFailureIsNeverGuessedBack()
    {
        var (m,s,j)=Harness();
        var partial=Initial with{Server=ProxyValue.Text("127.0.0.1:18000")};
        s.Interpose=()=>{s.External(partial);throw new IOException("synthetic interruption");};
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Set(18000));
        Assert.Equal(LeasePhase.Prepared,j.Data!.Phase);Assert.Equal(partial,s.State.Tuple);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());
        var restarted=new ProxyLeaseMachine(Owner with{Nonce=Guid.NewGuid()},j,s);
        Assert.Equal(ProxyChangeResult.NoLease,restarted.Clear());
        Assert.Equal(ProxyChangeResult.ReviewRequired,restarted.Set(18001));
        Assert.Equal(partial,s.State.Tuple);Assert.Equal(0,s.Changes);
    }
    [Fact] public void AnExistingEnabledExternalProxyIsRestoredNotMerelyDisabled()
    {
        var initial=Initial with {Enable=ProxyValue.Dword(1), Bypass=ProxyValue.Text("*.example.invalid;<local>")};
        var (m,s,j)=Harness(initial);
        Assert.Equal(ProxyChangeResult.Applied,m.Set(18000));
        Assert.Equal(ProxyChangeResult.AlreadyConfigured,m.Set(18000));
        Assert.Equal(1,s.Changes);Assert.Equal(ProxyChangeResult.Restored,m.Clear());
        Assert.Equal(initial,s.State.Tuple);
    }
    [Fact] public void NotificationWhenGuardChangedSinceCommitIsNotReportedAsConfirmed()
    {
        var (m,s,j)=Harness();m.Set(18000);
        s.External(s.State.Tuple with {Lan=ProxyValue.Raw(3,[1,2,99])});
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.ConfirmApplied());
        Assert.Equal(ProxyIssue.AfterNotification,m.LastIssue);
        Assert.Equal(1,s.Changes);Assert.Equal(LeasePhase.Diverged,j.Data!.Phase);
    }

    [Fact] public void RestartWithRestoredFullBaselineAcquiresFreshLeaseNotOldOwnership()
    {
        var (old,s,j)=Harness(); old.Set(18001);
        s.External(Initial);
        var fresh=Owner with {Pid=91,Nonce=Guid.NewGuid()};
        var m=new ProxyLeaseMachine(fresh,j,s,_=>true);
        Assert.Equal(ProxyChangeResult.Applied,m.Set(18002));
        Assert.Equal(fresh,j.Data!.Owner); Assert.Equal(Initial,j.Data.Before);
        Assert.Equal(2,s.Changes); Assert.Equal(ProxyChangeResult.Restored,m.Clear()); Assert.Equal(Initial,s.State.Tuple);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void LiveOrUnknownOwnerCannotBeForgottenEvenWhenBaselineMatches(bool explicitRepair)
    {
        var (old,s,j)=Harness(); old.Set(18001); s.External(Initial);
        var m=new ProxyLeaseMachine(Owner with {Pid=92,Nonce=Guid.NewGuid()},j,s,_=>false);
        var r=explicitRepair?m.RepairReviewed():m.Set(18002);
        Assert.Equal(ProxyChangeResult.ReviewRequired,r); Assert.Equal(Owner,j.Data!.Owner); Assert.Equal(1,s.Changes);
    }
    [Fact] public void CurrentAndRestartedTunGiveSameAnswerAfterProxyChange()
    {
        var (old,s,j)=Harness(); old.Set(18001); s.External(s.State.Tuple);
        Assert.Equal(ProxyChangeResult.ReviewRequired,old.ConfirmApplied());
        var m=new ProxyLeaseMachine(Owner with {Pid=91,Nonce=Guid.NewGuid()},j,s,_=>true);
        Assert.Equal(ProxyChangeResult.ReviewRequired,old.PrepareForTun()); Assert.Equal(ProxyChangeResult.ReviewRequired,m.PrepareForTun());
        var disabled=s.State.Tuple with {Enable=ProxyValue.Dword(0)}; s.External(disabled);
        Assert.Equal(ProxyChangeResult.NoLease,old.PrepareForTun()); Assert.Equal(ProxyChangeResult.NoLease,m.PrepareForTun());
        Assert.NotNull(j.Data); Assert.Equal(1,s.Changes);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void ConfirmedMaintenanceRetiresDeadOrBlockedOwnRecordButNeverWritesWindows(bool restart)
    {
        var (old,s,j)=Harness(); old.Set(18001); s.External(s.State.Tuple);
        Assert.Equal(ProxyChangeResult.ReviewRequired,old.ConfirmApplied());
        var m=restart?new ProxyLeaseMachine(Owner with {Pid=99,Nonce=Guid.NewGuid()},j,s,_=>true):old;
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.RepairReviewed());
        var baseline=s.State.Tuple with {Enable=ProxyValue.Dword(0),Bypass=ProxyValue.Text("retained")};
        s.External(baseline);
        Assert.Equal(ProxyChangeResult.RecordRetired,m.RepairReviewed());
        Assert.Null(j.Data); Assert.Equal(1,s.Changes); Assert.Equal(baseline,s.State.Tuple);
        Assert.Equal(ProxyChangeResult.Applied,m.Set(18001)); Assert.Equal(baseline,j.Data!.Before);
        Assert.Equal(ProxyChangeResult.Restored,m.Clear()); Assert.Equal(baseline,s.State.Tuple);
    }
    [Fact] public void ReceiptRetirementMustSucceedBeforeAnyFreshAcquisition()
    {
        var (old,s,j)=Harness(); old.Set(18001); s.External(Initial); j.FailRemove=true;
        var m=new ProxyLeaseMachine(Owner with {Pid=95,Nonce=Guid.NewGuid()},j,s,_=>true);
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Set(18002)); Assert.NotNull(j.Data);
        Assert.Equal(1,s.Changes); j.FailRemove=false;
        Assert.Equal(ProxyChangeResult.Applied,m.Set(18002));
    }
    [Fact] public void CorruptRecordNeverDeletedEvenByConfirmedRepair()
    {
        var (m,s,j)=Harness(); m.Set(18001); j.Unreadable=true;
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.Clear());
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.RepairReviewed());
        Assert.Equal(ProxyChangeResult.ReviewRequired,m.PrepareForTun()); Assert.NotNull(j.Data);
        Assert.Equal(1,s.Changes);
    }
    [Fact] public void NormalTunIfNoRecordDoesNotReadRegistry()
    {
        var (m,s,j)=Harness(); Assert.Equal(ProxyChangeResult.NoLease,m.PrepareForTun());
        Assert.Equal(0,s.Reads); Assert.Equal(0,s.Changes);
    }

    [Fact] public void CodecPreservesTypedMissingEmptyBinaryAndGuards()
    {
        var (m,s,j)=Harness(Initial with{Bypass=ProxyValue.Raw(0,[])});m.Set(15000);
        var b=ProxyLeaseCodec.Encode(j.Data!);Assert.Equal(j.Data,ProxyLeaseCodec.Decode(b));
        Assert.ThrowsAny<Exception>(()=>ProxyLeaseCodec.Decode(b[..^1]));
        Assert.Throws<InvalidDataException>(()=>ProxyLeaseCodec.Decode([..b,1]));
        b[0]^=1;Assert.Throws<InvalidDataException>(()=>ProxyLeaseCodec.Decode(b));
    }
    [Fact] public void CurrentUserProtectedJournalRoundtripOnlyInDisposableTestDirectory()
    {
        if(!OperatingSystem.IsWindows())return;
        string dir=Path.Combine(Path.GetTempPath(),"vantun-fake-lease-"+Guid.NewGuid().ToString("N"));
        var journal=new ProxyFileJournal(dir);
        // Exercise the file adapter alone with synthetic fields; never construct a production registry adapter.
        var record=new ProxyLease(Owner,LeasePhase.Committed,Initial,Initial,Initial.Desired(18000),42,52);
        var path=Path.Combine(dir,"wininet-proxy-lease.v1");
        try
        {
            using(var held=journal.Lock())
            {
                Assert.Null(journal.Read());journal.Save(record);Assert.Equal(record,journal.Read());
                Assert.NotEqual(ProxyLeaseCodec.Encode(record),File.ReadAllBytes(path));
                Assert.DoesNotContain("old-proxy.invalid",System.Text.Encoding.Unicode.GetString(File.ReadAllBytes(path)));
                Assert.Throws<IOException>(()=>journal.Lock());
                journal.Save(record with{Phase=LeasePhase.Restoring});Assert.Equal(LeasePhase.Restoring,journal.Read()!.Phase);
                var bytes=File.ReadAllBytes(path);Array.Resize(ref bytes,bytes.Length/2);File.WriteAllBytes(path,bytes);
                Assert.ThrowsAny<Exception>(()=>journal.Read());
                journal.Remove();Assert.Null(journal.Read());
            }
        }
        finally
        {
            foreach(var f in new[]{path,Path.Combine(dir,"wininet-proxy-lease.lock")})File.Delete(f);
            Directory.Delete(dir,false);
        }
    }
}
