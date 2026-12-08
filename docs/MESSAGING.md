# Kaban — RabbitMQ/MassTransit: API ждёт результат Worker


## Обязательный сценарий для коротких операций

```text
Client: POST /api/tasks
  |
  v
API: TaskController.Create -> IMediator.Send(CreateTaskCommand)
  | FluentValidation (зарегистрированный validator для Command)
  v
API: IRequestClient<TaskCreateEvent>.GetResponse<TaskCreateSuccess>(request, ct)
  |                              [ожидает; есть конечный timeout]
  v
RabbitMQ -> Worker: TaskCreateConsumer : IConsumer<TaskCreateEvent>
  |  проверить business rules и дубликаты
  |  сохранить Tasks через KabanDatabaseContext/PostgreSQL
  |  SaveChangesAsync (успех / commit)
  v
Worker: context.RespondAsync<TaskCreateSuccess>({ TaskId })
  |
  v
API: получить ответ, собрать TaskCreateResponseDto
  |
  v
Client: HTTP-ответ с данными Worker (включая TaskId)
```

**Ключевое правило:** API не завершает HTTP-запрос сразу после отправки сообщения; он ждёт ответа Worker либо истечения
тайм-аута. Обработка физически идёт в отдельном процессе Worker. Для чтения данных используется тот же request/response,
а не прямой доступ API к БД. **Схема обмена не предписывает конкретные HTTP-коды успеха.**

### Что значит «Worker публикует результат»

- Для **ожидающего запроса API** в существующей архитектуре применяется `RespondAsync<TSuccess>` в Worker и
  `GetResponse<TSuccess>` в API. MassTransit возвращает ответ на reply address и связывает его с request автоматически.
  Это **request/response**.
- `IPublishEndpoint.Publish<TCompleted>` — **публикация события** всем подписчикам, например будущему Realtime. Она **не
  ** вызывает завершение `IRequestClient.GetResponse<TSuccess>`; подменять ответ публикацией нельзя.
- Если нужен и ответ клиенту, и событие: **Worker сохраняет в БД → отвечает API через RespondAsync → отдельно публикует
  Completed event** (или сначала надёжно фиксирует outbox и выпускает событие, затем отвечает). Протокол публикуемого
  события не должен зависеть от того, держит ли HTTP-клиент соединение.
- Не заводи in-memory словарь `TaskCompletionSource`, подписку на произвольный `Publish` внутри контроллера или
  глобальный state только одного экземпляра API. Это ломается на нескольких API replicas, рестартах и гонках. Если
  команда отдельно требует ожидания именно *broadcast event*, нужна самостоятельная durable correlation архитектура;
  default проекта — MassTransit request/response.

## Что реально есть в `main`

| Участник            | Реализация                                                                                                              |
|---------------------|-------------------------------------------------------------------------------------------------------------------------|
| API HTTP            | `backend/src/Api/Features/Tasks/Presentation/TaskController.cs`, `POST /api/tasks`                                      |
| API MediatR         | `Features/Tasks/CreateTask/Command.cs`, `Handler.cs`, `IRequestClient<TaskCreateEvent>.GetResponse<TaskCreateSuccess>`  |
| API transport DI    | `Api/Program.cs`: `AddRequestClient<TaskCreateEvent>()`, `UsingRabbitMq`                                                |
| Контракты           | `backend/src/Contracts/Features/Tasks/TaskCreateEvent.cs`, `TaskCreateSuccess.cs`; namespace `Contracts.Features.Tasks` |
| Worker transport DI | `Worker/Program.cs`: `AddConsumer<TaskCreateConsumer>()`, `UsingRabbitMq`, `ConfigureEndpoints(context)`                |
| Worker DB           | `Worker/Infrastructure/Database/Program.cs`: `KabanDatabaseContext`; `Worker/Program.cs`: `AddDbContext(...UseNpgsql)`  |
| Worker обработчик   | `Worker/Features/Tasks/TaskCreateConsumer.cs`: `AddAsync` -> `SaveChangesAsync` -> `RespondAsync<TaskCreateSuccess>`    |
| Realtime            | SignalR Hub с JWT и consumer события `BoardChanged`                                                                     |

**Терминологический нюанс:** `TaskCreateEvent` в текущем коде по смыслу *запрос на создание*, а не публичное событие о
завершении. Для новых контрактов называй request `CreateTaskRequested`/`...Command`; при переименовании текущего типа
учитывай двустороннее изменение namespaces, wiring и совместимость.

### Известные несогласованности, которые агент должен проверить

1. Worker использует `using Contracts.Tasks`, а реальный контракт находится в `namespace Contracts.Features.Tasks`. Без
   согласованного namespace/ссылки consumer и API не смогут корректно работать с одним типом.
2. `Worker.csproj` содержит `<Reference Include="Contracts"><HintPath>..\Api\bin\Debug\net10.0\Contracts.dll</HintPath>`
   вместо нормального `<ProjectReference Include="..\Contracts\Contracts.csproj" />`.
3. `Api/Common/ApplicationRegistration.cs` подключает MediatR и `ValidationBehavior`, **но не сканирует/регистрирует
   FluentValidation validators**; валидатора `CreateTaskCommand` нет. Поэтому реальная API-валидация CreateTask не
   реализована, хотя pipeline есть.
4. `TaskController.Create` вызывает `CreatedAtAction(nameof(Create))`, но GET-by-ID route отсутствует; при отдельной
   правке HTTP-контроллера проверить маршрут, не копировать этот вызов как обязательный шаблон.
5. `docker-compose.yml` не задаёт Worker `ConnectionStrings__DefaultConnection`. Локальный `Worker/appsettings.json`
   указывает на `localhost:55432`, что неверно внутри Worker Docker-контейнера; нужно `postgres:5432`, сетевой Compose
   доступ и правильные dependency/health проверки.
6. В коде нет явно заданного общего request timeout, transport/application idempotency key, inbox/outbox, полноценных
   типизированных business errors и гарантированной проверки повторов. Не утверждай, что они реализованы.

## Тайм-аут, ошибки и повторное выполнение

### Состояние Task-операций

Изменяющие Task-запросы передают целочисленный `Idempotency-Key` через HTTP и `RequestId` в Contracts. Ключ глобально
уникален для запросов Tasks; клиент повторяет запрос с тем же значением. Worker хранит одну запись в `worker_operations`: автоинкрементный `operation_id`, уникальный
`request_id`, nullable `task_id`, `status`, `attempts`, `last_updated`, `lease_token`, `lease_until` и JSONB-ответ.
Состояние операции и изменение задачи фиксируются одной PostgreSQL-транзакцией. Повтор завершённой операции получает
сохранённый ответ.

Worker арендует операцию на две минуты с новым UUID `lease_token`; обновить запись может только владелец актуального
токена. При техническом исключении lease освобождается перед retry; после двух retry операция помечается
`DeadLettered`, а MassTransit переносит сообщение в `<endpoint>_error`. `ArgumentException` и `JsonException` идут туда
без retry. Ожидаемые бизнес-отказы остаются обычным ответом Worker и не запускают retry.

- Выбери конечный **настраиваемый** request timeout (dev-пример 30 сек; это пример, не текущая конфигурация) и передавай
  HTTP `CancellationToken`. Убедись, что timeout API/прокси согласован с бюджетом операции.
- `RequestTimeoutException`: API не получил Worker response вовремя. Возвращай документированную ошибку ожидания с
  безопасным ProblemDetails, **не** выдавай подтверждение отправки за выполненную работу. На текущем main exception
  handler использует 503, но это не настраивает тайм-аут само по себе.
- **Timeout не равен отмене операции.** Запрос мог остаться в очереди, Worker мог завершить запись в БД и ответить уже
  после того, как API перестал ждать. Поэтому мутация должна нести стабильный `OperationId`/idempotency key и Worker
  должен атомарно дедуплицировать и уметь повторно выдать результат.
- При ожидаемой бизнес-ошибке возвращай typed reply `NotFound`/`Conflict`/`Forbidden` и переводи его в правильный HTTP
  статус. Не кидай обычные domain errors просто ради HTTP 400 для всех.
- Техническое исключение consumer -> MassTransit `Fault<TRequest>` -> `RequestFaultException` в API. **Не** маскируй
  любую инфраструктурную аварию под 400; текущий handler для Fault так делает и требует доработки.
- Для Worker: limited retry/redelivery, `_error` queue, логирование correlation ID, outbox для согласования DB commit и
  дополнительного `Publish`, тесты на дубли. Никакой магии exactly-once.

## Обновление открытой доски

После создания или перемещения задачи Worker коммитит изменения, отвечает API через
`RespondAsync` и публикует `BoardChanged(BoardId)` в RabbitMQ. Realtime доставляет
событие через SignalR на `/hubs/boards` в группу доски. При подписке сервис проверяет
access JWT и запрашивает у Worker через `CheckBoardAccessRequest` право пользователя
на доску. Тайм-аут этой проверки составляет пять секунд.

Стенд перечитывает доску после события и после переподключения. Событие содержит
только идентификатор доски, поэтому повторная доставка приводит к повторному чтению.
В текущем локальном стеке один экземпляр Realtime. Событие публикуется отдельно от
транзакции PostgreSQL и при сбое публикации открытая вкладка может пропустить обновление.
Новый снимок при переподключении восстанавливает состояние доски.

## Как формируется ответ клиенту

- **Задачи:** DTO берёт `UserId` из `TaskSuccess`, сформированного Worker. Worker заполняет это поле и в снимке доски.
  Типы бизнес-отказов задач реализуют `ITaskFailed.Detail`, поэтому сообщение и идентификаторы доступны API при
  десериализации через общий интерфейс. Отказ ранжирования отправляется с конкретным типом контракта, а известные
  отказы задач отображаются в HTTP 404. При выпуске изменения API и Worker должны получить обновлённый Contracts.
- **Успешная операция:** API получает `TaskCreateSuccess` от Worker, извлекает `TaskId`, формирует
  `TaskCreateResponseDto` и возвращает DTO клиенту. Не выбирай HTTP success code исходя из самого факта использования
  брокера; это независимая деталь HTTP-контракта.
- **Невалидный ввод:** FluentValidation отклоняет запрос до RabbitMQ и возвращается ошибка валидации.
- **Бизнес-отказ Worker:** типизированный ответ об отсутствии данных, запрете или конфликте; API преобразует его в
  согласованный HTTP-ответ без маскировки под технический сбой.
- **Fault/timeout:** отдельная ошибка API; запрещено возвращать успешный DTO, если Worker не подтвердил результат.
- **Дополнительное событие:** `Publish<TCompleted>` служит подписчикам, не является ответом, который ожидает
  `GetResponse`.

В текущем `TaskController` используется `CreatedAtAction(nameof(Create))`; это реальная деталь исходного кода, **не
правило для новых контроллеров**. В рамках этой документации HTTP-контракт и C#-контроллер не меняются.

## Топология и инфраструктура

`IRequestClient<T>` по умолчанию публикует request и ждёт ответ на response endpoint MassTransit; ожидается **один
логический тип обработчика**, а несколько Worker-инстансов одной очереди балансируют запросы. Можно указать явный
endpoint/адрес для направленного request. Не выдумывай RabbitMQ topic-routing keys или ручные exchange names:
`cfg.ConfigureEndpoints(context)` использует соглашения MassTransit.

В Docker: API подключается к `rabbitmq:5672`; Worker — к `rabbitmq:5672`, PostgreSQL — к `postgres:5432`; с
Windows-хоста брокер доступен по `localhost:5672`, PostgreSQL — `localhost:55432`, management — `localhost:15672`.
Смотри актуальный `docker-compose.yml` прежде чем давать команды. Не запускай `docker compose down -v`.

## Проверка изменения фичи

Из корня: `dotnet build backend/Kaban.sln`, `dotnet test backend/Kaban.sln`, `docker compose config --quiet` при
изменении Compose. Интеграционный сценарий: неверный input не попал в MQ, успешный POST ждал commit Worker и получил ID,
бизнес-ошибка, технический fault, Worker недоступен, timeout + поздняя запись, повтор с тем же idempotency key,
публикация отдельного события (если реализована). Фактически выполненные проверки отделяй от предложенных.

Официальное описание MassTransit request/response: https://masstransit.io/documentation/concepts/requests

Для регистрации Users по прямому решению пользователя исключён механизм OperationId/Fingerprint и таблица операций. Повтор с занятым email возвращает 409; прежний успешный ответ не воспроизводится. Подробности: docs/AUTH.md.

## Размещение и имена контрактов

Контракты хранятся в `backend/src/Contracts/Features/<Feature>/`, сгруппированные по операциям:

```text
<Feature>/
  <Operation>/
    Request.cs
    Response.cs
  Common/
    Responses.cs
    Errors.cs
```

- `Request.cs` содержит тип запроса `<Operation><Entity>Request`.
- `Response.cs` содержит успешный ответ `<Operation><Entity>Success`.
- Ответы, используемые несколькими операциями, размещаются в `Common/Responses.cs`,
  общие бизнес-отказы — в `Common/Errors.cs`. Не создавай отдельный ответ операции,
  если она уже использует общий тип.
- Namespace соответствует папке: `Contracts.Features.<Feature>.<Operation>` или
  `Contracts.Features.<Feature>.Common`. Имя файла короткое, имя типа — полное.
- Создавай только необходимые папки и файлы.

Переименование типов и namespaces меняет идентификаторы сообщений MassTransit: API и Worker
нужно обновлять согласованно; сообщения старых типов в очередях не преобразуются автоматически.
