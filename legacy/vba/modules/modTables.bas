Attribute VB_Name = "modTables"
Option Explicit
Option Private Module
'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
'* Module     : modFMaterials
'* Created    : 21-08-2022 11:40
'* Author     : VBATools
'* Contacts   : http://vbatools.ru/ https://vk.com/vbatools
'* Copyright  : VBATools.ru
'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *


Public Function getValFromTabelMaterials(ByVal shName As String, ByVal tbName As String) As Variant
    Dim arr         As Variant
    On Error Resume Next
    With ThisWorkbook.Worksheets(shName)
        arr = .ListObjects(tbName).DataBodyRange.Value2
    End With
    On Error GoTo 0
    arr = addArr(arr)
    getValFromTabelMaterials = arr
End Function

Public Function addArr(ByVal arr As Variant) As Variant
    If Not IsArray(arr) And Not IsEmpty(arr) Then
        ReDim newArr(1 To 1, 1 To 1) As String
        newArr(1, 1) = arr
        addArr = newArr
    Else
        addArr = arr
    End If
End Function

Public Function filterTabelByFild(ByVal sFild As String, ByVal sKat As String) As Variant
    Dim arr         As Variant
    arr = getValFromTabelMaterials(modConst.SH_REFERENCES, modConst.TB_TEMP)
    If Not IsArray(arr) Then Exit Function
    Dim i           As Long
    Dim j           As Long
    Dim iCount      As Long
    iCount = UBound(arr, 1)
    ReDim arrNew(1 To 7, 1 To iCount) As String
    For i = 1 To iCount
        If arr(i, 3) = sFild And arr(i, 2) = sKat Then
            j = j + 1
            arrNew(1, j) = arr(i, 1)
            arrNew(2, j) = arr(i, 3)
            arrNew(3, j) = arr(i, 5)
            arrNew(4, j) = arr(i, 6)
            arrNew(5, j) = arr(i, 7)
            arrNew(6, j) = arr(i, 8)
            arrNew(7, j) = VBA.Format$(arr(i, 4), "DD.MM.YYYY")
        End If
    Next i
    If j > 0 Then
        ReDim Preserve arrNew(1 To 7, 1 To j) As String
        arr = WorksheetFunction.Transpose(arrNew)
        If Not ArrDemens(arr) Then
            iCount = UBound(arr, 1)
            ReDim arrNew(1 To 1, 1 To iCount)
            For i = 1 To iCount
                arrNew(1, i) = arr(i)
            Next i
            arr = arrNew
        End If
        
        filterTabelByFild = arr
    End If
End Function

Public Function ArrDemens(ByRef arr As Variant) As Boolean
    On Error GoTo endFun
    ArrDemens = True
    If UBound(arr, 2) Then
    End If
    Exit Function
endFun:
    ArrDemens = False
    Err.Clear
End Function

'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
'* Sub        : filterTabelByCol - фильтрование таблицы по номеру столбца
'* Created    : 11-11-2021 10:12
'* Author     : VBATools
'* Contacts   : http://vbatools.ru/ https://vk.com/vbatools
'* Copyright  : VBATools.ru
'* Argument(s):             Description
'*
'* ByVal shName As String  :
'* ByVal tbName As String  :
'* ByVal nameCol As String :
'* ByVal sortTupe As Byte  :
'*
'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
Public Sub filterTabelByCol(ByVal shName As String, ByVal tbName As String, ByVal nameCol As String, ByVal sortTupe As Byte)
    On Error GoTo errMsg
    Application.ScreenUpdating = False
    With ThisWorkbook.Worksheets(shName).ListObjects(tbName)
        .Sort.SortFields.Clear
        .Sort.SortFields.Add key:=Range(tbName & "[[#All],[" & nameCol & "]]"), SortOn:=xlSortOnValues, Order:=sortTupe, DataOption:=xlSortNormal
        With .Sort
            .header = xlYes
            .MatchCase = False
            .Orientation = xlTopToBottom
            .SortMethod = xlPinYin
            .Apply
        End With
    End With
    Application.ScreenUpdating = True
    Exit Sub
errMsg:
    Application.ScreenUpdating = True
    Call MsgBox("Error: " & Err.Number & " " & Err.Description, vbCritical, "Error:")
    Err.Clear
End Sub


