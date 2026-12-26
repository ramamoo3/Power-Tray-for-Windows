using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PowerTray.App;
using PowerTray.Core;
using PowerTray.Safety;
using PowerTray.Windows;

// Offline screenshot and layout checks. Never instantiate the controller or platform host.
internal static class Program
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static Measurement<T> M<T>(T value) => Measurement<T>.Ok(value,"Fixture",MeasurementQuality.Measured,"",Now);

    [STAThread]
    private static void Main(string[] args)
    {
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        var app = new PowerTray.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        var dest = Directory.CreateDirectory(args.FirstOrDefault() ?? "captures").FullName;
        foreach (string state in new[] { "Portable","Eco","Balanced","Performance","Dynamic","Unknown","Recovery","Monitoring" })
            Capture(state, dest);
        CaptureDashboards(dest);
        app.Shutdown();
    }

    private static void Capture(string name,string dest)
    {
        int m = name switch { "Eco" => 0,"Balanced" => 2,"Performance" => 3,_ => 1 };
        T Pick<T>(T a,T b,T c,T d) => new[] { a,b,c,d }[m];
        ProfileId mode=Pick(ProfileId.Eco,ProfileId.Portable,ProfileId.Balanced,ProfileId.Performance);
        bool recovery=name=="Recovery", monitoring=name=="Monitoring", uncertain=name=="Unknown", dynamicCurve=name=="Dynamic";
        var cfg=new AppConfig { AdaptiveEnabled=m!=3 && !monitoring, ManualPinnedProfile=m==3 ? mode : null,
            AutoSwitchRefreshRate=m==0,AllowAuditedOemHidControls=true,
            AccessLevel=monitoring? AccessLevel.Level0Monitoring:AccessLevel.Level1WindowsSafe };
        int hz=Pick(60,240,120,240), charge=Pick(68,79,82,42);
        double flow=Pick(3.8,0,12.6,-65.4), cpu=Pick(3,6,22,73), ram=Pick(14.4,23.7,21.5,26.3);
        int rpm=dynamicCurve?2400:Pick(2100,2600,2900,4000), rpm2=dynamicCurve?2400:Pick(2000,2500,2800,4000), gpu=Pick(0,1,12,92);
        int temp=Pick(53,64,69,78), gt=Pick(38,50,54,71);
        int watts=Pick(60,100,330,330);
        double used=Pick(0,412,2310,10035);
        var bat=BatterySnapshot.Empty() with { IsBatteryPresent=true, IsOnAcPower=M(true),ChargePercent=M(charge),
            CurrentCapacityMwh=M(63000u), SignedRateMw=M(uncertain?43442L:(long)(flow*1000)),
            IsCharging=flow>0,IsDischarging=flow<0,HasCapacityTrend=!uncertain };
        var th=ThermalFanSnapshot.Empty() with { CpuTempC=M(temp),GpuTempC=M(gt),Fan1Rpm=M(rpm),Fan2Rpm=M(rpm2),
            EcFanMode=M(dynamicCurve?"Manual":"Auto"),EcPerfMode=M("Balanced"),EcChargerWatts=M(watts),EcChargerKind=m>1?"main":"usb-c",
            EcChargerRawCode=(byte)Pick(3,7,18,18),EcLidLogoOn=M(false),IsVerifiedBlade16Hid=true };
        var gpuInfo=new GpuAdapterInfo("NVIDIA GeForce RTX 4080 Laptop GPU","","","",true,false,
            m==0?GpuPowerState.SleepingD3:GpuPowerState.AwakeD0Active,false,Array.Empty<string>(),
            gpu,used,11980,PowerWatts:Pick(0,3.9,18.4,140.0),PowerPercent:Pick(0,8,16,89),TemperatureC:gt);
        var source=Pick(PowerSourceKind.UsbPdLowPower,PowerSourceKind.UsbPdLimited,PowerSourceKind.OemFullPower,PowerSourceKind.OemFullPower);
        var snap=new TelemetrySnapshot(Now,bat,M(cpu),new[]{gpuInfo},new DisplayModeInfo("Panel",2560,1600,32,hz,true,true),
            source,false,false,false,false,null,Array.Empty<string>(),
            new MemorySnapshot(M(ram),M(32d),M(32-ram),M((int)Math.Round(ram/32*100))),
            CpuFrequencySnapshot.Empty() with {EffectiveGhz=M(Pick(1.12,1.83,2.45,4.38))},th,
            CpuPowerSnapshot.Empty() with { PackageWatts=M(Pick(7d,11d,22d,45d)) });
        var decision=new GovernorDecision(Now,Enum.Parse<GovernorState>(mode.ToString()),mode,ProfileCatalog.Get(mode),source,0,false,
            $"{mode} active — {ProfileCatalog.Get(mode).Summary}",Array.Empty<string>(),Array.Empty<string>())
            {TargetVerified=!monitoring,VerifiedProfile=monitoring?null:mode};
        var power=PowerPresentationBuilder.Build(snap,cfg,decision,Now);
        var fans=dynamicCurve
            ? new FanControlStatus(FanControlState.ManualConfirmed,2400,2400,rpm,rpm2,Now,null,null,null,null,0) { CurveActive=true }
            : new FanControlStatus(recovery?FanControlState.RecoveryPending:FanControlState.AutoConfirmed,
                null,null,rpm,rpm2,Now,null,null,null,null,0);
        var summary=dynamicCurve
            ? new FanSummaryForView(true,false,true,false,false,2400,2400,rpm,rpm2,fans.BadgeText,null,null,null,null)
            : new FanSummaryForView(recovery,recovery,false,!recovery,recovery,null,null,rpm,rpm2,fans.BadgeText,null,null,null,null);
        var view=TrayViewStateBuilder.Build(snap,cfg,decision,power,summary,JournalReadStatus.Valid,1,recovery,false,true);
        var history=new List<TelemetryHistorySample>();
        for(int n=0;n<=40;n++)
        {
            double Pulse(double x,double width)=>Math.Exp(-Math.Pow((n-x)/width,2));
            double cpuPct=cpu+40*Pulse(10,1.3)+9*Pulse(16,1.5)+18*Pulse(28,1)+10*Pulse(34,1.5)+Math.Sin(1.3*n)*3;
            double net=Pick(3.8+.35*Math.Sin(n*.82),n is 5 or 6 or 17 or 21 or 22 or 31 or 35?-0.99:0,12.6+1.6*Math.Cos(n*.6),-11-54.4*n/40+2*Math.Sin(n*.7));
            history.Add(new TelemetryHistorySample(Now.AddSeconds((n-40)*3),uncertain && n>35?null:n==40?flow:net,
                n==40?cpu:Math.Clamp(cpuPct,0,100),null,ram*100/32-.55*(40-n)/5,m!=0,
                GpuUtilizationPercent:n==40?gpu:Math.Clamp(gpu+42*Pulse(9,1)+15*Pulse(26,1)+6*Math.Sin(n*1.2),0,100),
                GpuVramPercent:used*100/11980+((n<8?18:n<23?25:n<33?29:0)*(m==1?1:0)),Source:source));
        }

        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(QuickFlyoutWindow);
        int opened=-1;
        bool restoreRequested=false;
        var w=(QuickFlyoutWindow)type.GetConstructors(flags).Single().Invoke(new object?[]{null,(Action<int>)(tab=>opened=tab),(Action)(()=>{}),(Action)(()=>restoreRequested=true)});
        string notice=dynamicCurve
            ? "Dynamic cooling active. The higher CPU or GPU demand sets both fans."
            : Pick("Eco verified — battery saving enabled.","Display verified at 240 Hz (was 60 Hz).","Balanced verified — display set to 120 Hz.","Performance active — discharging at 65.4 W.");
        object?[] frame={view,cfg,snap,history,decision,fans,true,recovery,null,monitoring?"Monitoring only":notice,m!=3,new[]{60,120,240}};
        var render=type.GetMethod("RenderFrame",flags)!;
        render.Invoke(w,frame);
        var panel=(Grid)w.Content;
        void Layout(double width,double height)
        {
            panel.Measure(new Size(width,height));
            panel.Arrange(new Rect(0,0,width,Math.Min(panel.DesiredSize.Height,height)));
            panel.UpdateLayout();
        }
        var fit = type.GetMethod("FitWorkArea",flags)!;
        fit.Invoke(w,new object[] { 1700d,1018d });
        Layout(w.Width,double.PositiveInfinity);
        double natural=panel.ActualHeight;
        void Save(string file)
        {
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth*1.5),(int)Math.Ceiling(panel.ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
            bitmap.Render(panel);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(dest,file+".png"));
            encoder.Save(output);
        }
        Save(name);
        void Check(bool valid,string what)
        {
            if(!valid) throw new InvalidOperationException(name+" — "+what);
        }
        T Find<T>(string id) => (T)w.FindName(id);
        Check(Find<CheckBox>("Level1Toggle").IsChecked==!monitoring,"control switch");
        foreach(var item in view.ProfileItems)
        {
            var button=Find<RadioButton>("Btn"+item.Id);
            Check(button.IsChecked==item.IsChecked && button.IsEnabled==item.IsEnabled,"profile "+item.Id);
            if(monitoring) Check(!button.IsEnabled,"profile must be disabled");
        }
        if(!monitoring && !recovery) Check(Find<RadioButton>("Btn"+mode).IsChecked==true,"mode");
        foreach(string id in new[]{"CapState","LogoState"})
            Check(w.FindName(id) is null, id+" dead read-only placeholder must be removed");
        Check(Find<Button>("BtnFanAuto").Visibility != Find<Button>("BtnDirectReturnToAuto").Visibility,
            "show exactly one Auto action");
        if(recovery) Check(Find<Button>("BtnDirectReturnToAuto").Visibility==Visibility.Visible,"return to OEM");
        if(recovery)
            Check(Find<Border>("RecoveryBanner").Visibility==Visibility.Visible &&
                Equals(Find<Button>("BtnRecoveryAction").Tag,"fan"),"fan recovery action");
        foreach(var (id,tab) in new[]{("Power",4),("Cpu",0),("Ram",0),("GpuUsage",3),("Vram",3)})
        {
            DependencyObject parent=Find<DependencyObject>("Flyout"+id+"Chart");
            while(parent is not Button && LogicalTreeHelper.GetParent(parent) is { } next) parent=next;
            opened=-1;
            ((Button)parent).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(opened==tab,id+" navigation");
        }
        Check(!restoreRequested,"navigation triggered restore");
        if(name=="Portable")
        {
            // Capture clean full-height expanded Why? drawer BEFORE mutating slider preview.
            type.GetField("_whyExpanded",flags)!.SetValue(w,true);
            render.Invoke(w,frame);
            Layout(w.Width,double.PositiveInfinity);
            Check(Find<Border>("WhyDrawer").Visibility==Visibility.Visible,"power details (expanded capture)");
            Save("PortableExpanded");
            type.GetField("_whyExpanded",flags)!.SetValue(w,false);
            render.Invoke(w,frame);
            Layout(w.Width,double.PositiveInfinity);

            var slider=Find<Slider>("FlyoutFanSlider");
            slider.Value=3200;
            var preview=Find<TextBlock>("FlyoutFanPreviewText");
            Check(preview.Text==$"{3200:N0} RPM" && Find<TextBlock>("CustomLabel").Text=="PREVIEW","slider preview");
            Check(slider.TickFrequency==100 && slider.LargeChange==500,"fan steps");
            var origin=slider.TranslatePoint(new Point(),panel);
            for(int n=1;n<=120;n++)
            {
                history[^1]=history[^1] with { CpuPercent=n%101 };
                frame[2]=snap with { CpuUtilizationPercent=M((double)(n%101)) };
                frame[3]=history.ToArray();
                render.Invoke(w,frame);
                Layout(w.Width,double.PositiveInfinity);
                Check(panel.ActualHeight==natural && origin==slider.TranslatePoint(new Point(),panel),"layout shifted");
                Check(slider.Value==3200 && preview.Text==$"{3200:N0} RPM","telemetry replaced slider preview");
            }
            Console.WriteLine("120 CPU refreshes: stable panel, slider position and preview");
        }
        var scroll=(ScrollViewer)w.FindName("RootScroll");
        Console.WriteLine($"{name}: {w.Width} × {natural} DIP, extent {scroll.ExtentHeight}");
        fit.Invoke(w,new object[] { 1280d,752d });
        Layout(w.Width,w.MaxHeight);
        if(name=="Eco")
        {
            Check(scroll.ScrollableHeight==0,"compact fit");
            Save("Compact");
        }
        foreach(var id in new[]{"Display","Thermals","Fans"})
        {
            var tile=Find<TextBlock>("Tile"+id+"Value");
            var bottom=tile.TranslatePoint(new Point(0,tile.ActualHeight),tile.Parent as UIElement);
            Check(bottom.Y<=((FrameworkElement)tile.Parent).ActualHeight+1,"compact "+id);
        }
        Layout(w.Width,630);
        if (scroll.ScrollableHeight<=0) throw new Exception("Scroll unreachable");
        if(name=="Portable") Save("ShortScreen");
        if(name=="Performance")
        {
            fit.Invoke(w,new object[] { 376d,1018d });
            Layout(w.Width,w.MaxHeight);
            Check(Grid.GetRow(Find<RadioButton>("BtnPerformance"))==1,"narrow profile grid");
            Check(Find<Grid>("Orb").Visibility==Visibility.Collapsed,"narrow power block");
        }
        type.GetField("_whyExpanded",flags)!.SetValue(w,true);
        render.Invoke(w,frame);
        Layout(w.Width,630);
        Check(Find<Border>("WhyDrawer").Visibility==Visibility.Visible,"power details");
        w.Close();
    }

    private static void CaptureDashboards(string dest)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var dashType = typeof(DashboardWindow);
        var w = (DashboardWindow)dashType.GetConstructors(flags).Single().Invoke(new object?[] { null });
        var root = (Grid)w.Content;
        root.Background = (Brush)w.FindResource("PbSolidBg");

        T Find<T>(string id) => (T)w.FindName(id);
        dashType.GetMethod("ApplyChartThemes", flags)!.Invoke(w, null);

        Find<TextBlock>("SidebarSubtitle").Text = "Active • Windows Safe";
        Find<Button>("SidebarVersionButton").Content = $"v{AppVersionInfo.Current}";
        Find<TextBlock>("FeedbackText").Text = "Portable power settings verified via DuplicatedScheme.";
        Find<Border>("FeedbackBanner").Background = (Brush)w.FindResource("PbAccentSubtleBg");
        Find<Border>("FeedbackBanner").Visibility = Visibility.Visible;

        void RenderDashboard(string fileName, double width = 1020, double height = 740)
        {
            root.Measure(new Size(width, height));
            root.Arrange(new Rect(0, 0, width, height));
            root.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * 1.25), (int)Math.Ceiling(height * 1.25), 120, 120, PixelFormats.Pbgra32);
            bitmap.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(dest, fileName + ".png"));
            encoder.Save(output);
        }

        // 1. Analytics tab (Page 0) — 100% synthetic sample readings, zero host PII
        w.SelectTab(0);
        Brush green = (Brush)w.FindResource("PbSuccessBrush");
        Brush accent = (Brush)w.FindResource("PbAccentBrush");
        Find<TextBlock>("DeviceMeta").Text = "Razer Blade 16 (2023) • Intel Core i9-13950HX (8P/16E) • BIOS 2.02 • Windows 11 24H2";
        Find<TextBlock>("OvPolicyTarget").Text = "Target • Portable  ·  Boost policy 35%";
        Find<TextBlock>("OvRecentFlow").Text = "Charging · 2 min avg +20.6 W on 100 W USB-C class";
        Find<Button>("OvPerformance").IsEnabled = false;
        Find<TextBlock>("OvBatPctBadge").Text = " • 79%";
        Find<TextBlock>("OvPowerArrow").Text = "▲";
        Find<TextBlock>("OvPowerArrow").Foreground = green;
        Find<TextBlock>("OvPowerWatts").Text = "+20.6 W";
        Find<TextBlock>("OvPowerWatts").Foreground = green;
        Find<TextBlock>("OvPowerExplain").Text = "USB-C connected • Firmware reports 100 W class (0x07)";
        Find<TextBlock>("OvPowerRange").Text = "Avg +20.6 W • Min +17.4 W • Max +24.1 W";
        Find<TextBlock>("OvPowerUseText").Text = "Use: ≥14.9 W";
        Find<TextBlock>("OvPowerInText").Text = "In: ≥35.5 W";
        Find<TextBlock>("OvPowerInText").Foreground = green;

        Find<TextBlock>("OvBatBigPct").Text = "79%";
        Find<TextBlock>("OvBatBigPct").Foreground = green;
        Find<TextBlock>("OvBatDelta").Text = "Session +3% (76% → 79%)";
        Find<TextBlock>("OvBatTrendSub").Text = "Session charge level (0–100%)";

        Find<TextBlock>("OvCpuVal").Text = "8%";
        Find<TextBlock>("OvCpuGhz").Text = "1.88 GHz • 14.9 W";
        Find<TextBlock>("OvCpuSub").Text = "Pkg 14.9 W (Cores 7.8 W • iGPU 1.1 W)";

        Find<TextBlock>("OvRamVal").Text = "64%";
        Find<TextBlock>("OvRamGb").Text = "20.5 / 32.0 GB";
        Find<TextBlock>("OvRamSub").Text = "Available 11.5 GB";

        Find<TextBlock>("OvGpuCardTitle").Text = "Discrete GPU (RTX 4080)";
        Find<TextBlock>("OvGpuVal").Text = "Asleep (D3)";
        Find<TextBlock>("OvGpuVal").Foreground = green;
        Find<TextBlock>("OvGpuSub").Text = "No external display attached • Wake-safe PnP state (zero GPU polling)";
        Find<TextBlock>("OvGpuResidencyText").Text = "GPU asleep (D3) for 94% of 120 s observed";

        Find<TextBlock>("OvDispVal").Text = "60 Hz";
        Find<TextBlock>("OvDispVal").Foreground = accent;
        Find<TextBlock>("OvDispSub").Text = "2560×1600 • Verified live";
        Find<TextBlock>("OvPlanSub").Text = "Windows Plan: Power Tray • Mode: Portable";

        Find<TextBlock>("OvThermalVal").Text = "58°C / 44°C";
        Find<TextBlock>("OvThermalSub").Text = "CPU-side / GPU (Razer EC)";
        Find<TextBlock>("OvFanVal").Text = "2,200 / 2,100";
        Find<TextBlock>("OvFanSub").Text = "OEM Auto • RPM (L / R)";

        var pwrPts = new List<double?>();
        var batPts = new List<double?>();
        var cpuPts = new List<double?>();
        var ramPts = new List<double?>();
        for (int i = 0; i < 60; i++)
        {
            pwrPts.Add(20.6 + 2.4 * Math.Sin(i * 0.35) + 0.9 * Math.Cos(i * 0.7));
            batPts.Add(76.0 + 3.0 * i / 59.0);
            cpuPts.Add(Math.Clamp(8.0 + 12.0 * Math.Exp(-Math.Pow((i - 16) / 2.6, 2)) + 9.0 * Math.Exp(-Math.Pow((i - 42) / 2.4, 2)) + 2.4 * Math.Sin(i * 0.55), 2, 48));
            ramPts.Add(63.2 + 0.8 * i / 59.0 + 0.45 * Math.Sin(i * 0.4));
        }
        Find<SparklineChart>("DashPowerChart").SetData(pwrPts);
        Find<SparklineChart>("DashBatPctChart").SetData(batPts);
        Find<SparklineChart>("DashCpuChart").SetData(cpuPts);
        Find<SparklineChart>("DashRamChart").SetData(ramPts);

        // Pre-layout once to size GpuSleepBarFill cleanly from actual width
        root.Measure(new Size(1020, 804));
        root.Arrange(new Rect(0, 0, 1020, 804));
        root.UpdateLayout();
        double barHostW = Find<Grid>("GpuSleepBarHost").ActualWidth;
        Find<Border>("GpuSleepBarFill").Width = Math.Max(0, barHostW * 0.94);
        RenderDashboard("DashboardAnalytics", 1020, 804);

        // 2. Processes tab (Page 7) — 100% synthetic workload with D0 dGPU VRAM holders, zero real host processes
        w.SelectTab(7);
        var procView = Find<ProcessAnalytics>("PageProcesses");
        var synthGpu = new GpuAdapterInfo(
            "NVIDIA GeForce RTX 4080 Laptop GPU", "", "", "", true, false,
            GpuPowerState.AwakeD0Active, false, Array.Empty<string>(),
            UtilizationPercent: 14, DedicatedVramUsedMb: 6540, DedicatedVramTotalMb: 11980,
            ActiveVramProcesses: new[] { "ollama_llama_server (6.2 GB)", "chrome (184 MB)" },
            PowerWatts: 18.4, PowerPercent: 16, TemperatureC: 51);
        typeof(ProcessAnalytics).GetMethod("SetSystemContext", flags)!.Invoke(procView, new object?[] { "+14.2 W", 16.4, 66, synthGpu });

        var accept = typeof(ProcessAnalytics).GetMethod("Accept", flags)!;
        const long MB = 1024L * 1024L;
        for (int f = 0; f < 60; f++)
        {
            double wave = Math.Sin(f * 0.30);
            double burst = Math.Exp(-Math.Pow((f - 36) / 3.4, 2));
            var rows = new List<ProcessActivity>
            {
                SynthProc(4120, "ollama_llama_server", 9.8 + 5.2 * burst + 1.1 * wave, 2650 * MB, 2410 * MB, 18.2 * MB * burst + 1.4 * MB, 0.3 * MB, 42, 418, TimeSpan.FromMinutes(38)),
                SynthProc(1840, "chrome", 4.6 + 1.4 * Math.Cos(f * 0.45), 3920 * MB, 3580 * MB, 3.1 * MB, 1.8 * MB, 96, 2480, TimeSpan.FromHours(3.2)),
                SynthProc(3104, "Code", 2.9 + 1.1 * Math.Sin(f * 0.4), 1480 * MB, 1340 * MB, 1.9 * MB, 0.9 * MB, 54, 1120, TimeSpan.FromHours(2.5)),
                SynthProc(5216, "Antigravity", 2.1 + 0.7 * Math.Cos(f * 0.3), 980 * MB, 910 * MB, 0.8 * MB, 0.5 * MB, 38, 864, TimeSpan.FromHours(1.8)),
                SynthProc(2290, "Spotify", 0.9 + 0.2 * wave, 420 * MB, 360 * MB, 0.4 * MB, 0.1 * MB, 29, 640, TimeSpan.FromHours(4.1)),
                SynthProc(6044, "WhatsApp", 0.5, 310 * MB, 275 * MB, 0.15 * MB, 0.08 * MB, 24, 512, TimeSpan.FromHours(4.1)),
                SynthProc(1412, "explorer", 0.4, 215 * MB, 188 * MB, 0.2 * MB, 0.05 * MB, 68, 1890, TimeSpan.FromHours(6.5)),
                SynthProc(7108, "PowerTray", 0.1, 68 * MB, 46 * MB, 0.02 * MB, 0.01 * MB, 14, 342, TimeSpan.FromHours(6.4)),
                SynthProc(880, "dwm", 0.7 + 0.2 * Math.Sin(f * 0.6), 164 * MB, 128 * MB, 0.0, 0.0, 18, 495, TimeSpan.FromHours(6.5)),
                SynthProc(4, "System", 0.6, 12 * MB, 4 * MB, 0.5 * MB, 0.9 * MB, 248, 3910, TimeSpan.FromHours(6.5)),
            };
            accept.Invoke(procView, new object[] { rows });
        }
        RenderDashboard("DashboardProcesses", 1020, 740);
        w.SelectTab(4);
        Find<TextBlock>("ChargeStatus").Text = "AC · 100 W class · Gaining charge";
        Find<TextBlock>("ChargeEvidence").Text = "Battery +24.0 W over 75 s · +0.420 Wh since baseline · Input watts unmeasured";
        Find<TextBlock>("ChargeWarning").Visibility = Visibility.Collapsed;
        var history = Find<TextBlock>("ChargeHistory");
        history.Text = string.Join(Environment.NewLine, new[] {
            "Dec 26 10:00:45  AC · 100 W class · Recovery · Gaining charge · 60.100 Wh (+0.100 Wh)",
            "Dec 26 10:00:20  AC · 100 W class · Checking recovery · 59.950 Wh (-0.050 Wh)",
            "Dec 26 10:00:05  AC · 100 W class · Capacity falling · 59.940 Wh (-0.060 Wh)",
            "Dec 26 10:00:00  AC · 100 W class · Checking flow · 60.000 Wh (0.000 Wh)" });
        ((Expander)LogicalTreeHelper.GetParent(LogicalTreeHelper.GetParent(history))).IsExpanded = true;
        Find<TextBlock>("BatPagePctHeader").Text = "79%";
        Find<TextBlock>("BatPagePctHeader").Foreground = green;
        Find<TextBlock>("BatPageFlowHeader").Text = "+25.0 W";
        Find<SparklineChart>("BatPctChart").SetData(Enumerable.Range(0,90).Select(i => (double?)(i < 63 ? 78 : 79)).ToArray());
        Find<SparklineChart>("BatPowerChart").SetData(Enumerable.Range(0,90).Select(i => (double?)(i < 14 ? -32 + Math.Cos(i) : 25 + 3*Math.Sin(i*.32))).ToArray());
        Find<TextBlock>("BatRecentFlow").Text = "Charging · 100 W USB-C class";
        var details = Find<StackPanel>("BatteryDetailsPanel");
        void Detail(string label, string value) =>
            dashType.GetMethod("AddKvRow", flags)!.Invoke(w, new object[] { details, label, value });
        Detail("Charge", "79%");
        Detail("Power source", "USB-C connected — Firmware reports 100 W class (0x07)");
        Detail("Battery net flow", "+25.0 W (Charging)");
        Detail("Expected adapter (hint)", "Auto detect");
        Detail("Active PD contract (V × A)", "Unknown — Requires an external meter");
        Detail("Measured wall input", "Unknown — Requires an external meter");
        Detail("EC charger class (0x078c)", "100 W class (0x07)");
        Detail("Partial estimate from CPU and battery", "≥39.9 W");
        Detail("Next step", "Monitor battery flow under your normal workload.");
        Detail("Voltage", "16.02 V (16020 mV)");
        Detail("Current / Full / Design", "60420 / 76500 / 95200 mWh");
        Detail("Estimated battery health", "80.4% (battery-reported estimate)");
        RenderDashboard("DashboardBattery");
        Console.WriteLine("Analytics, Processes and Battery captured with sample data.");
        w.Close();
    }

    private static ProcessActivity SynthProc(
        int pid, string name, double cpuPct, long workingBytes, long privateBytes,
        double readRate, double writeRate, int threads, int handles, TimeSpan age)
    {
        var sample = new ProcessSample(
            pid, name, 133700000000000000L + pid,
            (long)(age.Ticks * 0.08), (long)(age.Ticks * 0.02),
            workingBytes, privateBytes, (long)(workingBytes * 1.12),
            threads, handles, 1, 8,
            (ulong)(readRate * 30), (ulong)(writeRate * 30), 420, 180);
        return new ProcessActivity(sample, Math.Round(cpuPct, 1), readRate, writeRate, readRate > 0 ? 48 : 0, writeRate > 0 ? 18 : 0, 0, age);
    }
}
