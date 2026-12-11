namespace TemplateNamespace

open System
open Microsoft.Azure.Functions.Worker
open Microsoft.Extensions.Logging

type ``TimerFunction``(logger: ILogger<``TimerFunction``>) =
    let logger = if isNull logger then nullArg (nameof logger) else logger

    [<Function("TimerFunction")>]
    member _.Run([<TimerTrigger("0 */5 * * * *")>] timer: TimerInfo) =
        let nextOccurrence =
            if isNull timer.ScheduleStatus then Nullable<DateTime>()
            else Nullable(timer.ScheduleStatus.Next)

        logger.LogInformation("Timer triggered. Next occurrence: {NextOccurrence}", nextOccurrence)
