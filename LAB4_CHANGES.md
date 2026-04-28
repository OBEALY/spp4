# ЛР4 — Описание изменений

База: проект ЛР3 (`spp1.zip`).
Цель ЛР4 (по PDF): расширить собственное средство автотестирования.

---

## Что было сделано (быстрый обзор)

| # | Требование ЛР4 | Где смотреть |
|---|---|---|
| 1 | Параметризованные тесты через `yield return` | `MiniTestFramework/Attributes.cs:32-39`, `MiniTestFramework/TestRunner.cs:561-645` (FindTests) и `:648-694` (InvokeCaseSource) |
| 2 | События жизненного цикла пула потоков | `DynamicThreadPool/DynamicThreadPoolEvents.cs` (целиком), `DynamicThreadPool/DynamicThreadPool.cs:34-41` (объявления событий) |
| 3 | Фильтрация тестов делегатом по атрибутам | `MiniTestFramework/Attributes.cs:48-66`, `MiniTestFramework/Models.cs:12-21`, `MiniTestFramework/TestRunnerOptions.cs:21-24`, `MiniTestFramework/TestRunner.cs:81-118` (применение фильтра + ленивый BeforeAll) |
| 4 | (бонус) `AssertEx.That(Expression<Func<bool>>)` с разбором дерева | `MiniTestFramework/AssertEx.cs:160-308` |

Вся демонстрация — в `Program.cs` (см. ниже подробно).
Демонстрационные тесты — в `Tests/Lab4FeatureTests.cs`.

---

## 1. Параметризованные тесты через `yield return`

### Новый атрибут `TestCaseSourceAttribute`

`MiniTestFramework/Attributes.cs:32-39`

```csharp
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class TestCaseSourceAttribute(string sourceMemberName) : Attribute
{
    public string SourceMemberName { get; } = sourceMemberName;
}
```

Имя атрибута — это имя метода-итератора (static или instance) в том же тестовом классе, возвращающего `IEnumerable<object?[]>`. Метод можно писать с `yield return` — ленивая генерация набора тест-кейсов.

### Поддержка в раннере

`MiniTestFramework/TestRunner.cs:561-645` (метод `FindTests`)

В `FindTests` к каждому методу теперь собираются:
- `cases` — атрибуты `[TestCase]` (как в ЛР3, обратно совместимо)
- `sources` — атрибуты `[TestCaseSource]` (новое в ЛР4)

Для каждого `[TestCaseSource]` вызывается `InvokeCaseSource` (`TestRunner.cs:648-694`), который рефлексией ищет метод по имени, проверяет сигнатуру (без параметров, возвращает `IEnumerable`), вызывает и нормализует элементы (объект-массив, любая иная коллекция, либо одиночное значение).

### Демонстрация

`Tests/Lab4FeatureTests.cs:29-62`

```csharp
public static IEnumerable<object?[]> AddCases()
{
    yield return new object?[] { 1, 1, 2 };
    yield return new object?[] { 5, 7, 12 };
    yield return new object?[] { -3, 3, 0 };
    yield return new object?[] { 0, 0, 0 };
    yield return new object?[] { int.MaxValue - 1, 1, int.MaxValue };
}

[TestCaseSource(nameof(AddCases))]
[Priority(2)]
[Category("smoke")]
[Category("math")]
public void Add_FromYieldSource_ShouldReturnSum(int a, int b, int expected)
{
    AssertEx.Equal(expected, _math.Add(a, b));
}
```

Также поддерживается **instance-метод как источник** (`SubtractCases` в том же файле, `Tests/Lab4FeatureTests.cs:48-62`).

---

## 2. События жизненного цикла пула потоков

### Новые EventArgs

`DynamicThreadPool/DynamicThreadPoolEvents.cs` (новый файл целиком)

- `PoolLifecycleEventArgs` — старт/остановка пула.
- `WorkerLifecycleEventArgs` — создание/завершение worker-потока.
- `WorkItemEventArgs` — постановка задачи в очередь, начало/завершение выполнения.
- `WorkerHangSuspectedEventArgs` — обнаружено подозрение на зависание worker-а.

### События в пуле

`DynamicThreadPool/DynamicThreadPool.cs:34-41`

```csharp
public event EventHandler<PoolLifecycleEventArgs>? PoolStarted;
public event EventHandler<PoolLifecycleEventArgs>? PoolStopped;
public event EventHandler<WorkerLifecycleEventArgs>? WorkerStarted;
public event EventHandler<WorkerLifecycleEventArgs>? WorkerStopped;
public event EventHandler<WorkItemEventArgs>? TaskQueued;
public event EventHandler<WorkItemEventArgs>? TaskExecutionStarted;
public event EventHandler<WorkItemEventArgs>? TaskExecutionCompleted;
public event EventHandler<WorkerHangSuspectedEventArgs>? WorkerHangSuspected;
```

### Места, где события поднимаются

| Событие | Файл / строка |
|---|---|
| `PoolStarted` | `DynamicThreadPool.cs:189` (внутри `MonitorLoop`, после первой паузы — чтобы внешний код успел подписаться) |
| `PoolStopped` | `DynamicThreadPool.cs:178` (после фактического завершения worker-потоков) |
| `WorkerStarted` | `DynamicThreadPool.cs:512-521` (отложенный raise из `StartWorkerNoLock`) |
| `WorkerStopped` | `DynamicThreadPool.cs:537-545` (отложенный raise из `RemoveWorkerNoLock`) |
| `TaskQueued` | `DynamicThreadPool.cs:110-118` (внутри `Enqueue`, после освобождения лока) |
| `TaskExecutionStarted` | `DynamicThreadPool.cs:319-328` (в `WorkerLoop`, перед вызовом задачи) |
| `TaskExecutionCompleted` | `DynamicThreadPool.cs:364-374` (в `WorkerLoop`, после завершения, в т.ч. при сбое) |
| `WorkerHangSuspected` | `DynamicThreadPool.cs:460-469` (внутри `ReplaceHungWorkersNoLock`, отложенный raise) |

### Безопасный raise

`DynamicThreadPool.cs:640-658` — функция `SafeRaise<TArgs>`:
- проверяет null-handler;
- проходит по `GetInvocationList()`, чтобы исключение одного подписчика не отменяло уведомления остальных;
- ВСЕГДА вызывается ВНЕ внутреннего лока (`_gate`), что исключает дедлоки между подписчиком и кодом пула.

Для этого добавлен паттерн «отложенных событий»: каждая `*NoLock`-функция получает `List<Action> deferred`, в который складывает лямбды-вызовы события; вызывающий выполняет `InvokeDeferred(deferred)` после освобождения лока.

### Демонстрация

`Program.cs:67-117` — отдельный `DynamicThreadPool`, на который подписываемся на ВСЕ 8 событий. На пул накидываются 8 простых работ; собираются и печатаются первые 30 событий; полный журнал пишется в `bin/.../Lab4.PoolEvents.log`.

---

## 3. Фильтрация тестов делегатом по атрибутам

### Новые атрибуты-метаданные

`MiniTestFramework/Attributes.cs:48-66`

```csharp
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, AllowMultiple = true)]
public sealed class CategoryAttribute(string name) : Attribute { public string Name { get; } = name; }

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class PriorityAttribute(int value) : Attribute { public int Value { get; } = value; }

[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class AuthorAttribute(string name) : Attribute { public string Name { get; } = name; }
```

`Category` — `AllowMultiple` (тест может быть и `smoke`, и `math` одновременно). `Priority` и `Author` — одиночные.
Все атрибуты применимы и к классу, и к методу: значения класса наследуются методами, метод может переопределить.

### Класс `TestMetadata` (передаётся в делегат-фильтр)

`MiniTestFramework/Models.cs:12-21`

```csharp
public sealed class TestMetadata
{
    public required string ClassName { get; init; }
    public required string MethodName { get; init; }
    public required string DisplayName { get; init; }
    public required IReadOnlyCollection<string> Categories { get; init; }
    public required string? Author { get; init; }
    public required int? Priority { get; init; }
    public required string? Title { get; init; }
}
```

`Categories` — объединение классовых и методных категорий (с дедупликацией).
`Author` — методный, иначе классовый (из `[Author]` или из `[TestClassInfo(owner)]`).
`Priority` — методный из `[Priority]`, иначе из `[TestInfo(priority)]`, иначе классовый.
`Title` — из `[TestInfo(title)]`.

Сборка метаданных: `MiniTestFramework/TestRunner.cs:561-645` (локальная функция `BuildMeta` объявлена в `:601-610`).

### Делегат в опциях

`MiniTestFramework/TestRunnerOptions.cs:7-24`

```csharp
public sealed record TestRunnerOptions
{
    ...
    public Func<TestMetadata, bool>? TestFilter { get; init; }
    public string? TestFilterDescription { get; init; }
    ...
}
```

`TestRunnerOptions` стал **`record`** — нужен для копирования через `with { ... }` в `Program.cs`.

### Применение фильтра

`MiniTestFramework/TestRunner.cs:81-118` — в `ExecuteAsync`:

1. Сначала **обнаружение** всех тестов и сбор метаданных (`DiscoverTestClass`), без вызова `BeforeAll`.
2. Применение делегата `TestFilter` — несоответствующие тесты удаляются из `ClassContext.Tests`.
3. Если в классе после фильтра не осталось тестов — класс **выбрасывается целиком**, его `SharedContext` (если был) — `Dispose()`-ится; `BeforeAll`/`AfterAll` для него **не вызываются**.
4. Только для оставшихся классов вызывается `BeforeAll`, формируется список `plannedTests`, и они идут в пул.

Это важный момент: ленивое выполнение `BeforeAll` гарантирует, что фильтрация не запускает побочные эффекты и не приводит к ложным провалам (например, в `MathServiceTests.AfterAll` есть проверка `_beforeEachCalls > 0` — если бы все тесты класса были выкинуты фильтром, без этой ленивости проверка падала бы).

В лог пишется строка вида:
```
[FILTER] 'category=smoke': matched=4, skipped=21, total=25, classes-pruned=3.
```

### Демонстрация

`Program.cs:33-62` показывает два фильтра в одношаговом режиме:
- `m => m.Categories.Contains("smoke", StringComparer.Ordinal)` — только smoke-тесты.
- `m => (m.Priority is null || m.Priority <= 3) && !m.Categories.Contains("expression-demo", ...)` — приоритет ≤ 3 без демо-провалов.

Третий фильтр — `m => m.Categories.Contains("expression-demo", ...)` — используется в блоке разбора деревьев выражений (`Program.cs:124-145`).

И ещё один сценарий — нагрузочный (`Program.cs:151-165`) с фильтром `stableFilter`, который исключает сознательно проваливающиеся демо-тесты, чтобы сравнение фиксированного и динамического пула оставалось чистым.

---

## 4. (Бонус) `AssertEx.That(Expression<Func<bool>>)`

### Реализация

`MiniTestFramework/AssertEx.cs:160-308`

Метод:
```csharp
public static void That(Expression<Func<bool>> expression, string? message = null)
```

Алгоритм:
1. Компилирует выражение и вызывает (`expression.Compile().Invoke()`); ловит исключения.
2. Если вернулось `true` — выходит (тест зелёный).
3. При `false` (или исключении) — собирает детальное сообщение через `DescribeExpression` (`AssertEx.cs:212-281`):
   - **`BinaryExpression`** (`a == b`, `a > b`, `&&`, `||`, `+`, и т.д.) — печатает оператор, левый и правый операнды и их фактические значения.
   - **`UnaryExpression`** (`!x`, `-x`) — печатает оператор и значение операнда.
   - **`MethodCallExpression`** — печатает класс/метод, target (если есть) и значения всех аргументов.
   - **`MemberExpression`** — печатает класс/имя члена и значение.
   - **`ConstantExpression`** — печатает константу.
   - Любой другой узел — печатает `NodeType` и попытку вычисления.

Под-выражения вычисляются `SafeEvaluate` (`AssertEx.cs:280-300`), которая компилирует `Expression.Lambda<Func<object?>>(Convert(expression, typeof(object)))` (для value-типов — с боксингом). Любое исключение из вычисления превращается в `<threw ИмяИсключения: сообщение>` в выводе — то есть отчёт остаётся читаемым даже когда падает само поддерево.

`OperatorSymbol` (`AssertEx.cs:312-334`) переводит `ExpressionType` в человеческие символы (`==`, `!=`, `&&`, `+`, …).

### Пример вывода (при провале)

Тест `Tests/Lab4FeatureTests.cs:115-129`:

```csharp
AssertEx.That(() => price.Total == expectedTotal, "Total mismatch");
```
где `price.Total = 37.99m`, `expectedTotal = 999m`.

Сообщение `AssertionFailedException`:
```
Total mismatch :: (price.Total == expectedTotal)
  details:
  operator: == (Equal)
  left :  price.Total  =>  37.99
  right:  expectedTotal  =>  999
```

### Демонстрация в Program.cs

`Program.cs:124-145` запускает только `expression-demo` тесты, печатает сообщение каждой провалившейся проверки построчно.

---

## Изменения файла-в-файле (полный список)

### Новые файлы

| Файл | Назначение |
|---|---|
| `DynamicThreadPool/DynamicThreadPoolEvents.cs` | EventArgs-классы для всех событий пула |
| `Tests/Lab4FeatureTests.cs` | Демо-тесты для всех 4 возможностей ЛР4 |
| `LAB4_CHANGES.md` | Этот документ |

### Изменённые файлы

| Файл | Где / зачем |
|---|---|
| `MiniTestFramework/Attributes.cs` | строки **32-39** добавлен `TestCaseSourceAttribute`; **48-66** добавлены `CategoryAttribute`, `PriorityAttribute`, `AuthorAttribute` |
| `MiniTestFramework/Models.cs` | строки **12-21** добавлен класс `TestMetadata` |
| `MiniTestFramework/TestRunnerOptions.cs` | **7** класс заменён на `record`; **21-24** добавлены поля `TestFilter` и `TestFilterDescription` |
| `MiniTestFramework/TestRunner.cs` | целиком переписан: разделено обнаружение и инициализация (`DiscoverTestClass` без `BeforeAll`, **:303-354**), фильтрация (**:81-101**), ленивый `BeforeAll` (**:104-118**), сбор метаданных + `[TestCaseSource]` (`FindTests` **:561-645**), сам вызов источника (`InvokeCaseSource` **:648-694**) |
| `MiniTestFramework/AssertEx.cs` | строки **1-4** добавлены usings (`Linq.Expressions`, `Reflection`, `Text`); **160-308** добавлен метод `That` и его вспомогательные функции `DescribeExpression` (**212-281**), `SafeEvaluate` (**280-300**), `SafeFormat` (**302-310**), `OperatorSymbol` (**312-334**) |
| `DynamicThreadPool/DynamicThreadPool.cs` | строки **34-41** объявлены 8 событий; перестроен механизм сообщений на «отложенные события» (`List<Action> deferred`, `InvokeDeferred` **:622-635**, `SafeRaise` **:640-658**); raise-точки см. таблицу в разделе 2; восстановлены сломанные комментарии (`\\` → `//`) на строках 409, 433, 477; в `MonitorLoop` (**:181-225**) подъём `PoolStarted` (**:189**) перенесён на первую итерацию, чтобы подписки успевали отработать |
| `Program.cs` | целиком переписан: блоки **[ЛР4-1]…[ЛР4-4]** (фильтр smoke `:33-44`, фильтр priority `:48-62`, события пула `:67-117`, разбор деревьев `:124-145`); затем основная нагрузочная симуляция как в ЛР3 — но с фильтром `stableFilter` (`:151-153`), исключающим сознательно проваливающиеся демо-тесты |

### Без изменений

- `DynamicThreadPool/DynamicThreadPoolOptions.cs`
- `DynamicThreadPool/DynamicThreadPoolStatistics.cs`
- `DynamicThreadPool/DynamicThreadPoolSnapshot.cs`
- `MiniTestFramework/TimeoutAttribute.cs`
- `MiniTestFramework/Exceptions.cs`
- `MiniTestFramework/SharedContext.cs`
- `MiniTestFramework/SynchronizedTestOutput.cs`
- `MiniTestFramework/LoadSimulationOptions.cs`
- `MiniTestFramework/LoadSimulationReport.cs`
- `TestedProject/MathService.cs`
- `TestedProject/TextService.cs`
- `TestedProject/OrderPricingService.cs`
- `Tests/AppSharedContext.cs`
- `Tests/MathServiceTests.cs`
- `Tests/MetaAttributeTests.cs`
- `Tests/OrderPricingServiceTests.cs`
- `Tests/ParallelAndTimeoutDemoTests.cs`
- `ConsoleApp1.csproj`, `ConsoleApp1.sln`

---

## Как запустить и что увидеть

```bash
cd lab4/spp1/ConsoleApp1
dotnet run
```

В консоли последовательно появятся четыре блока ЛР4 + сравнительный нагрузочный отчёт:
1. **ЛР4-1: фильтр `smoke`** — параметризованный `Add_FromYieldSource_ShouldReturnSum` (5 кейсов из `yield return`) + `Smoke_AddBasic` + `That_PassingExpression_ShouldPass`. Все зелёные.
2. **ЛР4-2: фильтр `priority<=3`** — большая часть тестов из всех классов.
3. **ЛР4-3: события пула** — печатается до 30 первых событий и путь к полному журналу `Lab4.PoolEvents.log`.
4. **ЛР4-4: `expression-demo`** — два намеренно падающих теста; в сообщениях видны оператор, операнды и их фактические значения.
5. **Нагрузочный сценарий** — фиксированный vs динамический пул, всё как в ЛР3, но с фильтром, исключающим сознательно проваливающиеся демо-тесты.
