Attribute VB_Name = "modTempTabel"
'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
'* Module     : modTempTabel
'* Created    : 21-08-2022 17:52
'* Author     : VBATools
'* Contacts   : http://vbatools.ru/ https://vk.com/vbatools
'* Copyright  : VBATools.ru
'* * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * * *
Option Explicit
Option Private Module

Public Sub refreshDataTemp()
    Application.ScreenUpdating = False
    Call delDataTabel
    Call inserDataNew
    Application.ScreenUpdating = True
End Sub

Private Sub delDataTabel()
    On Error Resume Next
    With ThisWorkbook.Worksheets(modConst.SH_REFERENCES)
'        .ListObjects(modConst.TB_TEMP).DataBodyRange.Delete
        .ListObjects(modConst.TB_CATEGORY).DataBodyRange.Delete
        .ListObjects(modConst.TB_MATERIALS_TEMP).DataBodyRange.Delete
    End With
    On Error GoTo 0
End Sub

Private Sub inserDataNew()
    Dim arr         As Variant
    arr = getValFromTabelMaterials(modConst.SH_MATERIALS, modConst.TB_MATERIALS)
    If Not IsArray(arr) Then Exit Sub
    arr = UniqueValuesFromArray(arr, 1)
    Dim i           As Long
    Dim iCount      As Long
    iCount = UBound(arr, 1)
    For i = 1 To iCount
        If arr(i, 2) = vbNullString Then arr(i, 2) = modConst.NO_CATEGORY
    Next i
    With ThisWorkbook.Worksheets(modConst.SH_REFERENCES)
        .Cells(2, 1).Resize(UBound(arr, 1), UBound(arr, 2)).Value2 = arr
    End With
    Call filterTabelByCol(modConst.SH_REFERENCES, modConst.TB_TEMP, "Название материала", 1)
    Call filterTabelByCol(modConst.SH_REFERENCES, modConst.TB_TEMP, "Категория", 1)

    With ThisWorkbook.Worksheets(modConst.SH_REFERENCES)
        With .ListObjects(modConst.TB_TEMP)
            arr = .ListColumns("Категория").DataBodyRange.Value2
        End With
        arr = UniqueValuesFromArray(addArr(arr), 1)
    End With
    
    With ThisWorkbook.Worksheets(modConst.SH_REFERENCES)
        .Cells(2, 14).Resize(UBound(arr, 1), UBound(arr, 2)).Value2 = arr
    End With

    With ThisWorkbook.Worksheets(modConst.SH_REFERENCES)
        With .ListObjects(modConst.TB_TEMP)
            arr = .ListColumns("сцепка").DataBodyRange.Value2
        End With
        arr = UniqueValuesFromArray(addArr(arr), 1)
    End With
    With ThisWorkbook.Worksheets(modConst.SH_REFERENCES)
        .Cells(2, 21).Resize(UBound(arr, 1), UBound(arr, 2)).Value2 = arr
    End With
End Sub

Public Function UniqueValuesFromArray(ByVal arr As Variant, ByVal col As Long) As Variant
    ' перебирает все значения в столбце Col двумерного массива arr
    ' в поисках уникальных значений. Возвращает двумерный  массив
    ' содержащий строки уникальные значения из столбца col
    Dim i           As Long
    Dim j           As Integer
    Dim iColArr     As Integer
    iColArr = UBound(arr, 2)
    On Error Resume Next
    Dim coll        As New Collection
    Dim txtKey      As String
    Dim txtItem     As String
    For i = LBound(arr) To UBound(arr)
        txtKey = Trim(arr(i, col))
        txtItem = vbNullString
        For j = 1 To iColArr
            txtItem = txtItem & arr(i, j) & "||"
        Next j
        coll.Add txtItem, txtKey
    Next i
    Err.Clear
    On Error GoTo 0
    ReDim newArr(1 To coll.Count, 1 To iColArr)
    Dim arrItem     As Variant
    For i = 1 To coll.Count
        arrItem = VBA.Split(coll(i), "||")
        For j = 1 To iColArr
            newArr(i, j) = arrItem(j - 1)
        Next j
    Next i
    UniqueValuesFromArray = newArr
End Function
