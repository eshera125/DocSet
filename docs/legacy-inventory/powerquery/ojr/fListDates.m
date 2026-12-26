(ДатаНачала as date, ДатаОкончания as date )=>
let
    Источник = List.Dates(ДатаНачала , Number.From(Duration.Days(ДатаОкончания - ДатаНачала )) + 1, #duration(1, 0, 0, 0))
in
    Источник