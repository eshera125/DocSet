(sqlist)=> 
let
    result = List.Select( List.Transform( Splitter.SplitTextByDelimiter(",")(sqlist) , (x)=>  Text.Trim(x)), (y)=> y<>"")
in
    result