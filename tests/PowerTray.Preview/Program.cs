using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PowerTray.App;
using PowerTray.Core;
using PowerTray.Safety;

// Offline screenshot and layout checks. Never instantiate the controller or platform host.
internal static class Program
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static Measurement<T> M<T>(T value) => Measurement<T>.Ok(value,"Fixture",MeasurementQuality.Measured,"",Now);

    [STAThread]
    private static void Main(string[] args)
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var dest = Directory.CreateDirectory(args.FirstOrDefault() ?? "captures").FullName;
        foreach (string state in new[] { "Portable","Eco","Balanced","Performance","Unknown","Recovery","Monitoring" })
            Capture(state, dest);
        app.Shutdown();
    }

    private static void Capture(string name,string dest)
    {
        int m = name switch { "Eco" => 0,"Balanced" => 2,"Performance" => 3,_ => 1 };
        T Pick<T>(T a,T b,T c,T d) => new[] { a,b,c,d }[m];
        ProfileId mode=Pick(ProfileId.Eco,ProfileId.Portable,ProfileId.Balanced,ProfileId.Performance);
        bool recovery=name=="Recovery", monitoring=name=="Monitoring", uncertain=name=="Unknown";
        var cfg=new AppConfig { AdaptiveEnabled=m!=3 && !monitoring, ManualPinnedProfile=m==3 ? mode : null,
            AutoSwitchRefreshRate=m==0,AllowAuditedOemHidControls=true,
            AccessLevel=monitoring? AccessLevel.Level0Monitoring:AccessLevel.Level1WindowsSafe };
        int hz=Pick(60,240,120,240), charge=Pick(68,79,82,42);
        double flow=Pick(3.8,0,12.6,-65.4), cpu=Pick(3,6,22,73), ram=Pick(14.4,23.7,21.5,26.3);
        int rpm=Pick(2100,2600,2900,4000), rpm2=Pick(2000,2500,2800,4000), gpu=Pick(0,1,12,92);
        int temp=Pick(53,64,69,78), gt=Pick(38,50,54,71);
        int watts=Pick(60,100,330,330);
        double used=Pick(0,412,2310,10035);
        var bat=BatterySnapshot.Empty() with { IsBatteryPresent=true, IsOnAcPower=M(true),ChargePercent=M(charge),
            CurrentCapacityMwh=M(63000u), SignedRateMw=M(uncertain?43442L:(long)(flow*1000)),
            IsCharging=flow>0,IsDischarging=flow<0,HasCapacityTrend=!uncertain };
        var th=ThermalFanSnapshot.Empty() with { CpuTempC=M(temp),GpuTempC=M(gt),Fan1Rpm=M(rpm),Fan2Rpm=M(rpm2),
            EcFanMode=M("Auto"),EcPerfMode=M("Balanced"),EcChargerWatts=M(watts),EcChargerKind=m>1?"main":"usb-c",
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
        var fans=new FanControlStatus(recovery?FanControlState.RecoveryPending:FanControlState.AutoConfirmed,
            null,null,rpm,rpm2,Now,null,null,null,null,0);
        var summary=new FanSummaryForView(recovery,recovery,false,!recovery,recovery,null,null,rpm,rpm2,fans.BadgeText,null,null,null,null);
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
        string notice=Pick("Eco verified — battery saving enabled.","Display verified at 240 Hz (was 60 Hz).","Balanced verified — display set to 120 Hz.","Performance active — discharging at 65.4 W.");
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
            Check(w.FindName(id) is TextBlock, id+" must be read-only");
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
}
