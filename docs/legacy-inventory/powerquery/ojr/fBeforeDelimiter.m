(text)=>
let
    Источник = Number.From(Replacer.ReplaceText(Text.BeforeDelimiter(text, "]"),"[",""))
in
    Источник