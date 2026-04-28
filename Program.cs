using System.Text;
using DynamicThreadPoolModule;
using MiniTestFramework;

Console.OutputEncoding = Encoding.UTF8;

var runner = new TestRunner();
var assembly = typeof(Program).Assembly;
var outputDirectory = AppContext.BaseDirectory;
var simulation = LoadSimulationOptions.CreateDefault();

var minWorkers = ResolveArgument(args, index: 0, defaultValue: 1);
var dynamicMaxWorkers = ResolveArgument(
    args,
    index: 1,
    defaultValue: Math.Max(minWorkers + 3, Math.Min(Environment.ProcessorCount, 8)));

dynamicMaxWorkers = Math.Max(dynamicMaxWorkers, minWorkers);

var fixedOptions = CreateFixedOptions(minWorkers);
var dynamicOptions = CreateDynamicOptions(minWorkers, dynamicMaxWorkers);

Console.WriteLine("Лабораторная работа 4. Демонстрация новых возможностей фреймворка тестирования.");
Console.WriteLine($"Сценарий нагрузки: {simulation.TotalSubmissions} запусков тестов.");
Console.WriteLine($"Фиксированный режим: {fixedOptions.MinWorkerCount} потока(ов).");
Console.WriteLine($"Динамический режим: min={dynamicOptions.MinWorkerCount}, max={dynamicOptions.MaxWorkerCount}.");
Console.WriteLine();

// ============================================================
// ЛР4 БЛОК 1. Параметризованные тесты + фильтрация делегатами.
// ============================================================

Console.WriteLine("=== [ЛР4-1] Параметризованные тесты через yield return + фильтр по категории 'smoke' ===");
var smokeOptions = new TestRunnerOptions
{
    MinWorkerCount = 2,
    MaxWorkerCount = 4,
    DefaultTimeoutMilliseconds = 2_000,
    TestFilter = m => m.Categories.Contains("smoke", StringComparer.Ordinal),
    TestFilterDescription = "category=smoke"
};
var smokeReport = await runner.RunAsync(assembly, smokeOptions);
PrintTestReport("Фильтр smoke", smokeReport);
Console.WriteLine();

// ----------------------------------------------------------
Console.WriteLine("=== [ЛР4-2] Фильтр по приоритету (priority<=3) и автору ===");
var priorityOptions = new TestRunnerOptions
{
    MinWorkerCount = 2,
    MaxWorkerCount = 4,
    DefaultTimeoutMilliseconds = 2_000,
    TestFilter = m =>
        (m.Priority is null || m.Priority <= 3)
        && !m.Categories.Contains("expression-demo", StringComparer.Ordinal),
    TestFilterDescription = "priority<=3 AND !expression-demo"
};
var priorityReport = await runner.RunAsync(assembly, priorityOptions);
PrintTestReport("Фильтр priority<=3", priorityReport);
Console.WriteLine();

// ============================================================
// ЛР4 БЛОК 2. Подписка на события жизненного цикла пула потоков.
// Заводим отдельный экземпляр пула и крутим на нём независимые
// рабочие задания, чтобы наглядно увидеть все 8 событий.
// ============================================================
Console.WriteLine("=== [ЛР4-3] Подписка на события пула потоков ===");
var eventLog = new List<string>();

void log(string line)
{
    lock (eventLog)
    {
        eventLog.Add($"[{DateTime.Now:HH:mm:ss.fff}] {line}");
    }
}

var demoPoolOptions = smokeOptions.ToThreadPoolOptions();
using (var demoPool = new DynamicThreadPool(demoPoolOptions, line => Console.WriteLine($"[POOL-LOG] {line}")))
{
    demoPool.PoolStarted += (_, e) => log($"PoolStarted: reason={e.Reason}");
    demoPool.PoolStopped += (_, e) => log($"PoolStopped: reason={e.Reason}");
    demoPool.WorkerStarted += (_, e) => log($"WorkerStarted: id={e.WorkerId} reason={e.Reason} healthy={e.HealthyWorkerCount}");
    demoPool.WorkerStopped += (_, e) => log($"WorkerStopped: id={e.WorkerId} reason={e.Reason} healthy={e.HealthyWorkerCount}");
    demoPool.TaskQueued += (_, e) => log($"TaskQueued: #{e.WorkItemId} '{e.WorkName}' queue={e.QueueLength}");
    demoPool.TaskExecutionStarted += (_, e) => log($"TaskExecutionStarted: #{e.WorkItemId} '{e.WorkName}' worker=#{e.WorkerId} waited={e.WaitedInQueue.TotalMilliseconds:F1}ms");
    demoPool.TaskExecutionCompleted += (_, e) => log($"TaskExecutionCompleted: #{e.WorkItemId} '{e.WorkName}' worker=#{e.WorkerId} duration={e.ExecutionTime?.TotalMilliseconds:F1}ms faulted={e.Faulted}");
    demoPool.WorkerHangSuspected += (_, e) => log($"WorkerHangSuspected: id={e.WorkerId} on '{e.CurrentWorkName}' duration={e.ExecutionDuration.TotalMilliseconds:F1}ms");

    var workCompleted = new CountdownEvent(8);
    for (var i = 1; i <= 8; i++)
    {
        var workIndex = i;
        demoPool.Enqueue($"demo-work-{workIndex}", () =>
        {
            try
            {
                Thread.Sleep(80 + workIndex * 25);
            }
            finally
            {
                workCompleted.Signal();
            }
        });
    }

    workCompleted.Wait(TimeSpan.FromSeconds(15));
}

Console.WriteLine($"Собрано событий: {eventLog.Count}. Первые {Math.Min(eventLog.Count, 30)}:");
foreach (var line in eventLog.Take(30))
{
    Console.WriteLine("  " + line);
}
var poolEventLogPath = Path.Combine(outputDirectory, "Lab4.PoolEvents.log");
await File.WriteAllLinesAsync(poolEventLogPath, eventLog, Encoding.UTF8);
Console.WriteLine($"Полный журнал событий пула: {poolEventLogPath}");
Console.WriteLine();

// ============================================================
// ЛР4 БЛОК 3. AssertEx.That(Expression<Func<bool>>) —
// демонстрация разбора дерева выражений при провале.
// ============================================================
Console.WriteLine("=== [ЛР4-4] AssertEx.That + разбор дерева выражений при провале ===");
var expressionOptions = new TestRunnerOptions
{
    MinWorkerCount = 1,
    MaxWorkerCount = 2,
    DefaultTimeoutMilliseconds = 2_000,
    TestFilter = m => m.Categories.Contains("expression-demo", StringComparer.Ordinal),
    TestFilterDescription = "category=expression-demo"
};
var expressionReport = await runner.RunAsync(assembly, expressionOptions);
PrintTestReport("expression-demo", expressionReport);
Console.WriteLine("Сообщения провальных проверок (видно операнд/операнд/оператор):");
foreach (var failure in expressionReport.Results.Where(r => r.Status == TestStatus.Failed))
{
    Console.WriteLine($"  [{failure.DisplayName}]");
    foreach (var line in (failure.Message ?? string.Empty).Split(Environment.NewLine))
    {
        Console.WriteLine("    " + line);
    }
}
Console.WriteLine();

// ============================================================
// ЛР4 БЛОК 4. Сравнение фиксированного и динамического пула под нагрузкой
// (как и в ЛР3), но с лабораторным фильтром, исключающим сознательно
// падающие демонстрационные тесты.
// ============================================================
Func<TestMetadata, bool> stableFilter = m =>
    !m.Categories.Contains("expression-demo", StringComparer.Ordinal)
    && m.MethodName != "FailureDemo_ShouldBeReportedAsFailed";

var fixedSimulationOptions = fixedOptions with
{
    TestFilter = stableFilter,
    TestFilterDescription = "exclude intentionally-failing demos"
};
var dynamicSimulationOptions = dynamicOptions with
{
    TestFilter = stableFilter,
    TestFilterDescription = "exclude intentionally-failing demos"
};

var fixedLivePath = Path.Combine(outputDirectory, "Lab4.Fixed.Live.log");
var dynamicLivePath = Path.Combine(outputDirectory, "Lab4.Dynamic.Live.log");

Console.WriteLine("=== Запуск фиксированного пула (нагрузочный сценарий) ===");
LoadSimulationReport fixedReport;
await using (var output = new SynchronizedTestOutput(fixedLivePath))
{
    fixedReport = await runner.RunLoadSimulationAsync(assembly, fixedSimulationOptions, simulation, output);
}

Console.WriteLine();
Console.WriteLine("=== Запуск динамического пула (нагрузочный сценарий) ===");
LoadSimulationReport dynamicReport;
await using (var output = new SynchronizedTestOutput(dynamicLivePath))
{
    dynamicReport = await runner.RunLoadSimulationAsync(assembly, dynamicSimulationOptions, simulation, output);
}

var fixedReportPath = Path.Combine(outputDirectory, "Lab4.Fixed.Report.txt");
var dynamicReportPath = Path.Combine(outputDirectory, "Lab4.Dynamic.Report.txt");
var comparisonReportPath = Path.Combine(outputDirectory, "Lab4.Comparison.txt");

await File.WriteAllTextAsync(
    fixedReportPath,
    BuildDetailedReport("Фиксированный пул", simulation, fixedSimulationOptions, fixedReport),
    Encoding.UTF8);

await File.WriteAllTextAsync(
    dynamicReportPath,
    BuildDetailedReport("Динамический пул", simulation, dynamicSimulationOptions, dynamicReport),
    Encoding.UTF8);

var comparisonText = BuildComparisonText(simulation, fixedSimulationOptions, dynamicSimulationOptions, fixedReport, dynamicReport);
await File.WriteAllTextAsync(comparisonReportPath, comparisonText, Encoding.UTF8);

Console.WriteLine();
Console.WriteLine("=== Итог ===");
Console.WriteLine(fixedReport.ToConsoleText("Фиксированный пул"));
Console.WriteLine();
Console.WriteLine(dynamicReport.ToConsoleText("Динамический пул"));
Console.WriteLine();
Console.WriteLine(comparisonText);
Console.WriteLine();
Console.WriteLine($"Отчёт фиксированного режима: {fixedReportPath}");
Console.WriteLine($"Отчёт динамического режима:  {dynamicReportPath}");
Console.WriteLine($"Сравнение режимов:          {comparisonReportPath}");
Console.WriteLine($"Лог фиксированного режима:  {fixedLivePath}");
Console.WriteLine($"Лог динамического режима:   {dynamicLivePath}");
Console.WriteLine($"Журнал событий пула:        {poolEventLogPath}");

static int ResolveArgument(string[] args, int index, int defaultValue)
{
    if (args.Length > index
        && int.TryParse(args[index], out var parsed)
        && parsed > 0)
    {
        return parsed;
    }

    return defaultValue;
}

static TestRunnerOptions CreateFixedOptions(int workers)
{
    return new TestRunnerOptions
    {
        MinWorkerCount = workers,
        MaxWorkerCount = workers,
        ScaleUpStep = 1,
        DefaultTimeoutMilliseconds = 2_000,
        WorkerIdleTimeout = TimeSpan.FromSeconds(2),
        QueueWaitThreshold = TimeSpan.FromMilliseconds(400),
        MonitorInterval = TimeSpan.FromMilliseconds(250),
        WorkerHangThreshold = TimeSpan.FromSeconds(5),
        ShutdownJoinTimeout = TimeSpan.FromMilliseconds(800)
    };
}

static TestRunnerOptions CreateDynamicOptions(int minWorkers, int maxWorkers)
{
    return new TestRunnerOptions
    {
        MinWorkerCount = minWorkers,
        MaxWorkerCount = maxWorkers,
        ScaleUpStep = 1,
        DefaultTimeoutMilliseconds = 2_000,
        WorkerIdleTimeout = TimeSpan.FromSeconds(1.5),
        QueueWaitThreshold = TimeSpan.FromMilliseconds(250),
        MonitorInterval = TimeSpan.FromMilliseconds(200),
        WorkerHangThreshold = TimeSpan.FromSeconds(5),
        ShutdownJoinTimeout = TimeSpan.FromMilliseconds(800)
    };
}

static void PrintTestReport(string title, TestRunReport report)
{
    Console.WriteLine($"-- {title}: total={report.Total}, passed={report.Passed}, failed={report.Failed}, errors={report.Errored}, timeouts={report.TimedOut}, time={report.Duration.TotalMilliseconds:F1}ms --");
    foreach (var r in report.Results)
    {
        var msg = string.IsNullOrWhiteSpace(r.Message) ? string.Empty : $" :: {r.Message.Replace(Environment.NewLine, " ")}";
        Console.WriteLine($"  {r.Status,-8} {r.DisplayName}{msg}");
    }
}

static string BuildDetailedReport(
    string title,
    LoadSimulationOptions simulation,
    TestRunnerOptions options,
    LoadSimulationReport report)
{
    return string.Join(
        Environment.NewLine,
        [
            report.ToConsoleText(title),
            string.Empty,
            "=== Конфигурация ===",
            $"Min workers: {options.MinWorkerCount}",
            $"Max workers: {options.MaxWorkerCount}",
            $"Scale step: {options.ScaleUpStep}",
            $"Idle timeout: {options.WorkerIdleTimeout.TotalMilliseconds:F0} ms",
            $"Queue wait threshold: {options.QueueWaitThreshold.TotalMilliseconds:F0} ms",
            $"Monitor interval: {options.MonitorInterval.TotalMilliseconds:F0} ms",
            $"Hang threshold: {options.WorkerHangThreshold.TotalMilliseconds:F0} ms",
            $"Filter: {options.TestFilterDescription ?? "<none>"}",
            string.Empty,
            "=== Сценарий нагрузки ===",
            FormatSimulation(simulation),
            string.Empty,
            "=== Результаты тестов ===",
            report.TestReport.ToFileText()
        ]);
}

static string BuildComparisonText(
    LoadSimulationOptions simulation,
    TestRunnerOptions fixedOptions,
    TestRunnerOptions dynamicOptions,
    LoadSimulationReport fixedReport,
    LoadSimulationReport dynamicReport)
{
    var fixedMs = fixedReport.TestReport.Duration.TotalMilliseconds;
    var dynamicMs = dynamicReport.TestReport.Duration.TotalMilliseconds;
    var speedup = dynamicMs > 0d ? fixedMs / dynamicMs : 0d;

    return string.Join(
        Environment.NewLine,
        [
            "=== Сравнение эффективности ===",
            $"Подач по сценарию: {simulation.TotalSubmissions}",
            $"Фиксированный пул: min=max={fixedOptions.MinWorkerCount}",
            $"Динамический пул: min={dynamicOptions.MinWorkerCount}, max={dynamicOptions.MaxWorkerCount}",
            $"Время фиксированного режима: {fixedMs:F1} ms",
            $"Время динамического режима:  {dynamicMs:F1} ms",
            $"Ускорение динамического режима: {speedup:F2}x",
            $"Максимум потоков (фиксированный): {fixedReport.PoolStatistics.MaxObservedWorkers}",
            $"Максимум потоков (динамический):  {dynamicReport.PoolStatistics.MaxObservedWorkers}",
            $"Максимальная очередь (фиксированный): {fixedReport.PoolStatistics.MaxObservedQueueLength}",
            $"Максимальная очередь (динамический):  {dynamicReport.PoolStatistics.MaxObservedQueueLength}",
            $"Замещающие потоки (фиксированный): {fixedReport.PoolStatistics.ReplacementWorkersCreated}",
            $"Замещающие потоки (динамический):  {dynamicReport.PoolStatistics.ReplacementWorkersCreated}",
            $"Подозрения на зависание (фиксированный): {fixedReport.PoolStatistics.SuspectedHungWorkers}",
            $"Подозрения на зависание (динамический):  {dynamicReport.PoolStatistics.SuspectedHungWorkers}",
            $"Итоги тестов (фиксированный): passed={fixedReport.TestReport.Passed}, failed={fixedReport.TestReport.Failed}, errors={fixedReport.TestReport.Errored}, timeouts={fixedReport.TestReport.TimedOut}",
            $"Итоги тестов (динамический):  passed={dynamicReport.TestReport.Passed}, failed={dynamicReport.TestReport.Failed}, errors={dynamicReport.TestReport.Errored}, timeouts={dynamicReport.TestReport.TimedOut}"
        ]);
}

static string FormatSimulation(LoadSimulationOptions simulation)
{
    return string.Join(
        Environment.NewLine,
        simulation.Phases.Select((phase, index) =>
            $"{index + 1}. {phase.Name}: submissions={phase.SubmissionCount}, interval={phase.IntervalBetweenSubmissions.TotalMilliseconds:F0} ms, pauseAfter={phase.PauseAfterPhase.TotalMilliseconds:F0} ms"));
}
