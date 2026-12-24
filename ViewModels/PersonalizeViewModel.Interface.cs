using System;
using System.Threading;
using System.Threading.Tasks;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public partial class PersonalizeViewModel
{
    private readonly SemaphoreSlim _interfaceWriteGate = new(1,1);
    [ObservableProperty] public partial bool AdvancedSettings { get; private set; }
    [ObservableProperty] public partial bool ReduceMotion { get; private set; }

    internal void LoadInterfacePreferences(ClientPreferences p)
    {
        AdvancedSettings=p.AdvancedSettings;
        ReduceMotion=p.ReduceMotion;
        MotionPolicy.ReduceMotion=ReduceMotion;
    }

#if ZLV_SMOKE_TEST
    // A view loaded with synthetic VMs can exercise the real command path without reading AppData.
    internal ClientPreferences? InterfaceSmokePreferences { get; set; }
#endif
    internal async Task<bool> SetInterfacePreferenceAsync(bool? advanced=null,bool? reduceMotion=null)
    {
        await _interfaceWriteGate.WaitAsync();
        try
        {
#if ZLV_SMOKE_TEST
            if (InterfaceSmokePreferences is { } demo)
            {
                if(advanced.HasValue) demo.AdvancedSettings=advanced.Value;
                if(reduceMotion.HasValue) demo.ReduceMotion=reduceMotion.Value;
                LoadInterfacePreferences(demo);
                return true;
            }
#endif
            var s=await LoadWritableSettingsAsync();
            if(s==null)return false;
            var p=s.Preferences;
            bool oldMode=p.AdvancedSettings,oldMotion=p.ReduceMotion;
            if(advanced.HasValue)p.AdvancedSettings=advanced.Value;
            if(reduceMotion.HasValue)p.ReduceMotion=reduceMotion.Value;
            if((p.AdvancedSettings!=oldMode || p.ReduceMotion!=oldMotion) && !await _settings.SaveSettingsAsync(s))
            {
                p.AdvancedSettings=oldMode; p.ReduceMotion=oldMotion;
                return false;
            }
            LoadInterfacePreferences(p);
            return true;
        }
        catch(Exception ex)
        {
            System.Diagnostics.Debug.WriteLine("[Settings mode] "+ex.GetType().Name);
            return false;
        }
        finally { _interfaceWriteGate.Release(); }
    }

    [RelayCommand]
    private async Task EditAdvancedTun()
    {
        // This is a settings editor only: no UAC, interface, DNS, registry or core commands.
        if (IsProxyRunning?.Invoke()==true) return;
        var current=await LoadWritableSettingsAsync();
        if(current==null)return;
        if(current.UseTunConfigProfile)
        {
            await _dialogs.ShowErrorAsync(Loc.GetString("SettingsMode_TunEditorTitle"),Loc.GetString("SettingsMode_CustomTunOwns"));
            return;
        }
        // Never allow the dialog to mutate the shared in-memory settings before Save.
        var edit=new AppSettings { TunMtu=current.TunMtu,TunOutboundInterface=current.TunOutboundInterface,
            TunIpv6Enabled=current.TunIpv6Enabled,TunLeakGuardEnabled=current.TunLeakGuardEnabled };
        if(!await _dialogs.ShowTunConfirmationDialogAsync(edit,settingsOnly:true) || IsProxyRunning?.Invoke()==true) return;
        var latest=await LoadWritableSettingsAsync();
        if(latest==null || latest.UseTunConfigProfile || IsProxyRunning?.Invoke()==true) return;
        var old=(latest.TunMtu,latest.TunOutboundInterface,latest.TunIpv6Enabled,latest.TunLeakGuardEnabled);
        (latest.TunMtu,latest.TunOutboundInterface,latest.TunIpv6Enabled,latest.TunLeakGuardEnabled)=
            (edit.TunMtu,edit.TunOutboundInterface,edit.TunIpv6Enabled,edit.TunLeakGuardEnabled);
        if(!await _settings.SaveSettingsAsync(latest))
        {
            (latest.TunMtu,latest.TunOutboundInterface,latest.TunIpv6Enabled,latest.TunLeakGuardEnabled)=old;
            await _dialogs.ShowErrorAsync(L.Settings_InvalidTitle,Loc.GetString("SettingsMode_SaveFailed"));
        }
    }
}
