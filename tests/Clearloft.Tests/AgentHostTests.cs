using System.Globalization;
using Clearloft.Agent;
using Clearloft.Agent.Contracts;
using Clearloft.Localization;

namespace Clearloft.Tests;

public sealed class AgentHostTests
{
    private const string AgentVersion = "0.1.4";

    [Fact]
    public void Update_status_reports_the_last_found_version()
    {
        var state = new AgentState(AgentVersion, () => { });
        var checkedAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        state.Publish(new AgentStatus("0.2.0", checkedAt));

        AgentResponse response = state.Handle(new AgentRequest(AgentCommands.UpdateStatus));

        Assert.True(response.Ok);
        Assert.Equal(AgentProtocol.Version, response.ProtocolVersion);
        Assert.Equal(AgentVersion, response.AgentVersion);
        Assert.Equal("0.2.0", response.AvailableVersion);
        Assert.Equal(checkedAt, response.LastUpdateCheckUtc);
        Assert.Null(response.Error);
    }

    [Fact]
    public void A_fresh_state_reports_no_check_until_a_result_is_published()
    {
        var state = new AgentState(AgentVersion, () => { });

        AgentResponse before = state.Handle(new AgentRequest(AgentCommands.UpdateStatus));
        Assert.Null(before.LastUpdateCheckUtc);
        Assert.Null(before.AvailableVersion);

        var checkedAt = new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);
        state.Publish(new AgentStatus(null, checkedAt));

        AgentResponse after = state.Handle(new AgentRequest(AgentCommands.UpdateStatus));
        Assert.Equal(checkedAt, after.LastUpdateCheckUtc);
    }

    [Fact]
    public void A_notice_stays_pending_until_it_is_shown()
    {
        var notices = new PendingNotice();
        var shown = new List<string>();

        notices.Offer("0.2.0", lastNotifiedVersion: null);
        Assert.Null(notices.TryShow(_ => false));
        Assert.Equal("0.2.0", notices.Version);

        Assert.Equal("0.2.0", notices.TryShow(version => { shown.Add(version); return true; }));
        Assert.Null(notices.Version);
        Assert.Null(notices.TryShow(_ => throw new InvalidOperationException("Nothing is pending.")));
        Assert.Equal(["0.2.0"], shown);
    }

    [Fact]
    public void Each_check_result_replaces_the_pending_notice()
    {
        var notices = new PendingNotice();

        notices.Offer("0.2.0", lastNotifiedVersion: "0.2.0");
        Assert.Null(notices.Version);

        notices.Offer("0.2.1", lastNotifiedVersion: "0.2.0");
        Assert.Equal("0.2.1", notices.Version);

        // A later check without a newer version drops the notice.
        notices.Offer(null, lastNotifiedVersion: "0.2.0");
        Assert.Null(notices.Version);
    }

    [Fact]
    public void Hello_reports_the_same_status()
    {
        var state = new AgentState(AgentVersion, () => { });
        state.Publish(new AgentStatus("0.2.0", null));

        AgentResponse response = state.Handle(new AgentRequest(AgentCommands.Hello));

        Assert.True(response.Ok);
        Assert.Equal("0.2.0", response.AvailableVersion);
    }

    [Fact]
    public void Exit_is_acknowledged()
    {
        int exits = 0;
        var state = new AgentState(AgentVersion, () => exits++);

        AgentResponse response = state.Handle(new AgentRequest(AgentCommands.Exit));

        Assert.True(response.Ok);
        Assert.Equal(1, exits);
    }

    [Fact]
    public void An_unknown_command_is_refused()
    {
        int exits = 0;
        var state = new AgentState(AgentVersion, () => exits++);

        AgentResponse response = state.Handle(new AgentRequest("nope"));

        Assert.False(response.Ok);
        Assert.NotNull(response.Error);
        Assert.Equal(0, exits);
    }

    [Fact]
    public void The_lease_lasts_six_seconds()
    {
        var clock = new FakeTimeProvider();
        var lease = new ViewLease(clock);
        Assert.False(lease.IsActive);

        lease.Renew();
        clock.Advance(TimeSpan.FromSeconds(5.9));
        Assert.True(lease.IsActive);

        clock.Advance(TimeSpan.FromSeconds(0.1));
        Assert.False(lease.IsActive);
        Assert.Equal(TimeSpan.FromSeconds(6), ViewLease.Length);
    }

    [Fact]
    public void A_snapshot_request_renews_the_lease_and_returns_the_view()
    {
        var clock = new FakeTimeProvider();
        var lease = new ViewLease(clock);
        int requested = 0;
        var state = new AgentState(AgentVersion, () => { }, lease, () => requested++);
        var system = new Clearloft.Memory.SystemMemory(1, 1, 1, 1, 1, 1, null, null, null, null, null);
        var view = new MemoryView(clock.GetUtcNow().UtcDateTime, system, [], 0, [], true);
        state.PublishMemory(view);

        AgentResponse response = state.Handle(new AgentRequest(AgentCommands.MemorySnapshot));

        Assert.True(response.Ok);
        Assert.Same(view, response.Memory);
        Assert.True(lease.IsActive);
        Assert.Equal(1, requested);
    }

    [Fact]
    public void A_snapshot_before_the_first_view_returns_no_memory()
    {
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { });

        AgentResponse response = state.Handle(new AgentRequest(AgentCommands.MemorySnapshot));

        Assert.True(response.Ok);
        Assert.Null(response.Memory);
    }

    [Fact]
    public void A_set_focus_request_is_queued_and_answered_at_once()
    {
        int queued = 0;
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { }, () => queued++);
        var status = new FocusStatus(FocusPhase.Off, 0, 0, [], null);
        state.PublishFocus(status);
        var request = new AgentRequest(AgentCommands.SetFocus, Enable: true);

        AgentResponse response = state.Handle(request);

        Assert.True(response.Ok);
        Assert.Same(status, response.Focus);
        Assert.Equal(1, queued);
        Assert.True(state.Work.TryDequeue(out AgentRequest? work));
        Assert.Same(request, work);
        Assert.True(state.Work.IsEmpty);
    }

    [Fact]
    public void A_set_focus_request_without_a_value_is_refused()
    {
        int queued = 0;
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { }, () => queued++);

        AgentResponse response = state.Handle(new AgentRequest(AgentCommands.SetFocus));

        Assert.False(response.Ok);
        Assert.NotNull(response.Error);
        Assert.Equal(0, queued);
        Assert.True(state.Work.IsEmpty);
    }

    [Fact]
    public void A_restart_request_without_an_app_id_is_refused()
    {
        int queued = 0;
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { }, () => queued++);

        AgentResponse restart = state.Handle(new AgentRequest(AgentCommands.RestartApp));
        AgentResponse end = state.Handle(new AgentRequest(AgentCommands.EndAndRestartApp, AppId: " "));

        Assert.False(restart.Ok);
        Assert.NotNull(restart.Error);
        Assert.False(end.Ok);
        Assert.Equal(0, queued);
        Assert.True(state.Work.IsEmpty);

        // With an id, both are queued for the window thread like setFocus.
        var request = new AgentRequest(AgentCommands.RestartApp, AppId: "g1");
        Assert.True(state.Handle(request).Ok);
        Assert.True(state.Handle(new AgentRequest(AgentCommands.EndAndRestartApp, AppId: "g1")).Ok);
        Assert.Equal(2, queued);
        Assert.True(state.Work.TryDequeue(out AgentRequest? work));
        Assert.Same(request, work);
    }

    [Fact]
    public void Set_startup_app_is_queued()
    {
        int queued = 0;
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { }, () => queued++);
        var request = new AgentRequest(AgentCommands.SetStartupApp, AppId: "run:user:discord", Enable: false);

        AgentResponse response = state.Handle(request);

        Assert.True(response.Ok);
        Assert.Equal(1, queued);
        Assert.True(state.Work.TryDequeue(out AgentRequest? work));
        Assert.Same(request, work);
    }

    [Fact]
    public void Set_startup_app_without_an_id_or_a_value_is_refused()
    {
        int queued = 0;
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { }, () => queued++);

        AgentResponse noId = state.Handle(new AgentRequest(AgentCommands.SetStartupApp, AppId: " ", Enable: true));
        AgentResponse noValue = state.Handle(new AgentRequest(AgentCommands.SetStartupApp, AppId: "run:user:discord"));

        Assert.False(noId.Ok);
        Assert.NotNull(noId.Error);
        Assert.False(noValue.Ok);
        Assert.NotNull(noValue.Error);
        Assert.Equal(0, queued);
        Assert.True(state.Work.IsEmpty);
    }

    [Fact]
    public void A_startup_id_in_a_crash_note_has_no_control_characters_and_at_most_100_characters()
    {
        Assert.Equal("run:user:ab", AgentHost.NoteId("run:user:a\r\nb\u0000"));
        Assert.Equal(100, AgentHost.NoteId(new string('x', 500)).Length);
    }

    [Fact]
    public void Refresh_startup_is_queued()
    {
        int queued = 0;
        var state = new AgentState(AgentVersion, () => { }, new ViewLease(new FakeTimeProvider()), () => { }, () => queued++);
        var request = new AgentRequest(AgentCommands.RefreshStartup);

        Assert.True(state.Handle(request).Ok);
        Assert.Equal(1, queued);
        Assert.True(state.Work.TryDequeue(out AgentRequest? work));
        Assert.Same(request, work);
    }

    [Fact]
    public void The_tray_menu_shows_focus_mode()
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            var state = new AgentState(AgentVersion, () => { });

            IReadOnlyList<TrayMenuItem> items = state.BuildMenu(startWithWindows: false, checkForUpdates: false, notifications: false, focus: true);

            Assert.Equal(
                [AgentState.MenuOpen, 0, AgentState.MenuStartWithWindows, AgentState.MenuCheckForUpdates, AgentState.MenuNotifications, AgentState.MenuFocus, 0, AgentState.MenuExit],
                items.Select(item => item.Id));
            TrayMenuItem focus = items.Single(item => item.Id == AgentState.MenuFocus);
            Assert.Equal(7, AgentState.MenuFocus);
            Assert.True(focus.Checked);
            Assert.Equal("Focus mode", focus.Text);
            Assert.False(state.BuildMenu(false, false, false, focus: false).Single(item => item.Id == AgentState.MenuFocus).Checked);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Fact]
    public void One_leak_notice_per_app_per_day()
    {
        var clock = new FakeTimeProvider();
        var throttle = new LeakNoticeThrottle(clock);
        Assert.True(throttle.ShouldNotify("a"));

        throttle.MarkShown("a");
        clock.Advance(TimeSpan.FromHours(23));
        Assert.False(throttle.ShouldNotify("a"));
        Assert.True(throttle.ShouldNotify("b"));

        clock.Advance(TimeSpan.FromHours(1));
        Assert.True(throttle.ShouldNotify("a"));
        Assert.Equal(TimeSpan.FromHours(24), LeakNoticeThrottle.Quiet);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(59, 1)]
    [InlineData(150, 2)]
    [InlineData(-30, 1)]
    public void The_hours_in_a_leak_notice_are_whole_and_at_least_one(int minutes, int expected)
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal(expected, LeakNoticeThrottle.WholeHours(now.AddMinutes(-minutes), now));
    }

    [Fact]
    public void The_start_command_line_carries_the_arguments()
    {
        const string path = @"C:\Program Files\Clearloft\Clearloft.exe";
        const string id = "My App \"x\" dir\\";

        string line = AgentHost.CommandLine(path, LaunchArguments.ForMemory(id));
        IReadOnlyList<string> parts = LaunchArguments.Split(line);

        Assert.Equal([path, "--memory", id], parts);
        Assert.Equal(id, LaunchArguments.MemoryAppId(parts.Skip(1).ToList()));
        Assert.Equal("\"" + path + "\"", AgentHost.CommandLine(path, null));
    }

    [Fact]
    public void The_notice_goes_to_the_largest_growth_that_is_not_throttled()
    {
        var clock = new FakeTimeProvider();
        var throttle = new LeakNoticeThrottle(clock);
        Clearloft.Memory.LeakSuspect Suspect(string id, long growth) =>
            new(id, id, new Clearloft.Memory.LeakTrend(clock.UtcNow.UtcDateTime, growth, 1));
        Clearloft.Memory.LeakSuspect[] both = [Suspect("a", 100), Suspect("b", 200)];

        Assert.Equal("b", throttle.Pick(both)?.AppId);
        throttle.MarkShown("b");
        Assert.Equal("a", throttle.Pick(both)?.AppId);
        throttle.MarkShown("a");
        Assert.Null(throttle.Pick(both));
        Assert.Null(throttle.Pick([]));
    }

    [Fact]
    public void An_old_settings_file_without_notifications_means_on()
    {
        string folder = Path.Combine(Path.GetTempPath(), "clearloft-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, AgentSettingsStore.FileName), "{\"startWithWindows\":true}");
            Assert.True(new AgentSettingsStore(folder).Load().Notifications);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void The_menu_shows_update_only_when_one_was_found()
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
            var state = new AgentState(AgentVersion, () => { });

            IReadOnlyList<TrayMenuItem> without = state.BuildMenu(startWithWindows: true, checkForUpdates: false, notifications: false);
            Assert.DoesNotContain(without, item => item.Id == AgentState.MenuUpdate);
            Assert.Equal(
                [AgentState.MenuOpen, 0, AgentState.MenuStartWithWindows, AgentState.MenuCheckForUpdates, AgentState.MenuNotifications, AgentState.MenuFocus, 0, AgentState.MenuExit],
                without.Select(item => item.Id));
            Assert.True(without.Single(item => item.Id == AgentState.MenuStartWithWindows).Checked);
            Assert.False(without.Single(item => item.Id == AgentState.MenuCheckForUpdates).Checked);
            Assert.False(without.Single(item => item.Id == AgentState.MenuNotifications).Checked);

            state.Publish(new AgentStatus("0.2.0", null));
            IReadOnlyList<TrayMenuItem> with = state.BuildMenu(startWithWindows: false, checkForUpdates: true, notifications: true);
            Assert.Equal(
                ["Open Clearloft", "", "Start with Windows", "Check for updates", "Notifications", "Focus mode", "Update to 0.2.0", "", "Exit"],
                with.Select(item => item.Separator ? "" : item.Text));
            Assert.Equal(AgentState.MenuNotifications, with[4].Id);
            Assert.Equal(AgentState.MenuUpdate, with[6].Id);
            Assert.True(with[1].Separator);
            Assert.True(with[7].Separator);
            Assert.True(with[4].Checked);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("en", "Tray_Open", "Open Clearloft")]
    [InlineData("es", "Tray_Open", "Abrir Clearloft")]
    [InlineData("pt", "Tray_Open", "Abrir o Clearloft")]
    [InlineData("en", "Tray_StartWithWindows", "Start with Windows")]
    [InlineData("es", "Tray_StartWithWindows", "Iniciar con Windows")]
    [InlineData("pt", "Tray_StartWithWindows", "Iniciar com o Windows")]
    [InlineData("en", "Tray_CheckForUpdates", "Check for updates")]
    [InlineData("es", "Tray_CheckForUpdates", "Buscar actualizaciones")]
    [InlineData("pt", "Tray_CheckForUpdates", "Procurar atualizações")]
    [InlineData("en", "Tray_UpdateTo", "Update to {0}")]
    [InlineData("es", "Tray_UpdateTo", "Actualizar a {0}")]
    [InlineData("pt", "Tray_UpdateTo", "Atualizar para {0}")]
    [InlineData("en", "Tray_Exit", "Exit")]
    [InlineData("es", "Tray_Exit", "Salir")]
    [InlineData("pt", "Tray_Exit", "Sair")]
    [InlineData("en", "Notice_UpdateTitle", "Clearloft {0} is available")]
    [InlineData("es", "Notice_UpdateTitle", "Clearloft {0} está disponible")]
    [InlineData("pt", "Notice_UpdateTitle", "O Clearloft {0} está disponível")]
    [InlineData("en", "Notice_UpdateText", "Click to see what's new and update.")]
    [InlineData("es", "Notice_UpdateText", "Haz clic para ver las novedades y actualizar.")]
    [InlineData("pt", "Notice_UpdateText", "Clica para ver as novidades e atualizar.")]
    [InlineData("en", "Tray_Notifications", "Notifications")]
    [InlineData("es", "Tray_Notifications", "Notificaciones")]
    [InlineData("pt", "Tray_Notifications", "Notificações")]
    [InlineData("en", "Notice_LeakTitle", "{0} keeps using more memory")]
    [InlineData("es", "Notice_LeakTitle", "{0} usa cada vez más memoria")]
    [InlineData("pt", "Notice_LeakTitle", "O {0} usa cada vez mais memória")]
    [InlineData("en", "Notice_LeakText", "+{0} in {1} h. Click to see it in Clearloft.")]
    [InlineData("es", "Notice_LeakText", "+{0} en {1} h. Haz clic para verlo en Clearloft.")]
    [InlineData("pt", "Notice_LeakText", "+{0} em {1} h. Clica para ver no Clearloft.")]
    [InlineData("en", "Tray_FocusMode", "Focus mode")]
    [InlineData("es", "Tray_FocusMode", "Modo concentración")]
    [InlineData("pt", "Tray_FocusMode", "Modo foco")]
    public void The_new_strings_exist_in_every_language(string culture, string key, string expected)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(expected, Loc.Get(key));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
