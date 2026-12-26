Attribute VB_Name = "UDF"
Option Explicit
Function ConcatenateAI(delimiter As String, ParamArray values() As Variant) As String
    Dim result As String
    Dim i As Integer
    
    For i = LBound(values) To UBound(values)
        If Not IsEmpty(values(i)) Then
            If result <> "" Then
                result = result & delimiter
            End If
            result = result & values(i)
        End If
    Next i
    
    ConcatenateAI = result
End Function

Function Combine_Values(delimiter As String, ignore_empty As Boolean, ParamArray Text() As Variant)
    ' TeachExcel.com
    Dim piece  As Variant
    Dim element As Variant
    Dim i      As Long
    Dim newArray() As Variant
    ' Counter variable
    ' This will help us build the array that will hold the output.
    i = 0
    ' Loop through all of the values that we would like to combine.
    For Each piece In Text
        ' Check if the current value is a Range or not.
        If TypeName(piece) = "Range" Then
            ' If here, this "piece" is, in fact, a Range.
            ' Loop through the Range.
            For Each element In piece
                ' Check if the user wants to ignore empty cells.
                If Not ignore_empty Or Not element = "" Then
                    ' Resize the array so that it can hold the new output value.
                    ReDim Preserve newArray(i)
                    ' Add the current range's value to the array.
                    newArray(i) = element
                    ' Increment the value used to build the array.
                    i = i + 1
                End If
            Next
        Else
            ' This value is not a Range.
            ' Check if the user wants to ignore empty cells.
            If Not ignore_empty Or Not piece = "" Then
                ' Resize the array so that it can hold the new output value.
                ReDim Preserve newArray(i)
                ' Add the current value to the array.
                newArray(i) = piece
                ' Increment the value used to build the array.
                i = i + 1
            End If
        End If
    Next
    ' Combine the output values from our array using the Join() function
    ' and output the result to the spreadsheet.
    Combine_Values = Join(newArray, delimiter)
End Function
