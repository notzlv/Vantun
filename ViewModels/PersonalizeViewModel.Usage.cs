using System;
using System.Globalization;
using XrayUI.Helpers;
using XrayUI.Models;

namespace XrayUI.ViewModels;

public partial class PersonalizeViewModel
{
    [ObservableProperty] public partial string LocalUsageSummary { get; private set; } = "";

    internal void SetLocalUsage(UsageTotals? stats)
    {
        if(stats is not { } s){ LocalUsageSummary=Loc.GetString("Usage_Unavailable");return; }
        static string Time(long seconds)=>string.Format(CultureInfo.CurrentCulture,"{0}:{1:D2}:{2:D2}",
            seconds/3600,(seconds/60)%60,seconds%60);
        LocalUsageSummary=Loc.Format("Usage_Today",Time(s.TodaySeconds),s.TodayRecoveries)
            +Environment.NewLine+Loc.Format("Usage_Week",Time(s.WeekSeconds),s.WeekRecoveries);
    }
}
