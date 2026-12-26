(sqlist)=> 
let
    result = List.Select( List.Transform( Splitter.SplitTextByDelimiter(";",QuoteStyle.None)(sqlist) , (x)=>  Text.Trim( Text.BeforeDelimiter(Text.Replace(x,"[",""),"]") )), (y)=> y<>"")
in
    result