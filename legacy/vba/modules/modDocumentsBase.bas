Attribute VB_Name = "modDocumentsBase"
Option Explicit

Sub новая_база_актов()
    Лист3.Unprotect

    Dim rcount, lLastRow, id_act, n As Variant
    Application.ScreenUpdating = False
    rcount = Range("т_База_актов").Rows.Count
    lLastRow = Range("т_База_актов").row + rcount - 1
    id_act = 1

    Лист3.Cells(lLastRow, Range("т_База_актов[id]").column).value = id_act

    '    Application.ScreenUpdating = True
    protect_Acts
End Sub

Public Sub новая_база_материалов()
    Application.ScreenUpdating = False

    Dim sel         As String
    Dim a, lLastRow As Long
    Dim ws          As Worksheet
    Dim tbl         As ListObject

    Set ws = Лист4
    Set tbl = ws.ListObjects("т_Материалы")

    ws.Unprotect

    lLastRow = Range("т_Материалы").row + Range("т_Материалы").Rows.Count - 1
    a = 1

    ws.Cells(lLastRow, Range("т_Материалы[id материала]").column).value = a

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    If Len(Dir(ThisWorkbook.Path & "\3_Материалы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\3_Материалы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\3_Материалы\" & a

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец т_Схемы[id]
    '    ws.Cells(lLastRow, Range("т_Материалы[id материала]").Column).Hyperlinks.Add _
         '            Anchor:=Cells(lLastRow, Range("т_Материалы[id материала]").Column), _
         '            Address:=NewFolderPath, _
         '            TextToDisplay:="Открыть папку"
    ws.Hyperlinks.Add _
            Anchor:=ws.Cells(lLastRow, ws.Range("т_Материалы[id материала]").column), _
            Address:=NewFolderPath

    '    sel = ActiveCell.Address
    '    условное_форм sel
    protect_Materials
    Application.ScreenUpdating = True
End Sub

Public Sub новая_база_схем()
    'Application.ScreenUpdating = False

    Dim sel         As String
    Dim a, lLastRow As Long
    Dim ws          As Worksheet
    Dim tbl         As ListObject

    Set ws = Лист7
    Set tbl = ws.ListObjects("т_Схемы")

    ws.Unprotect

    lLastRow = Range("т_Схемы").row + Range("т_Схемы").Rows.Count - 1
    a = 1

    ws.Cells(lLastRow, Range("т_Схемы[id]").column).value = a

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    If Len(Dir(ThisWorkbook.Path & "\1_Схемы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\1_Схемы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\1_Схемы\" & a

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец т_Схемы[id]
    '    ws.Cells(lLastRow, Range("т_Схемы[id]").Column).Hyperlinks.Add _
         '            Anchor:=Cells(lLastRow, Range("т_Схемы[id]").Column), _
         '            Address:=NewFolderPath
    ws.Hyperlinks.Add _
            Anchor:=ws.Cells(lLastRow, ws.Range("т_Схемы[id]").column), _
            Address:=NewFolderPath

    Application.ScreenUpdating = True
End Sub

Public Sub новая_база_протоколов()
    'Application.ScreenUpdating = False

    Dim sel         As String
    Dim a, lLastRow As Long
    Dim ws          As Worksheet
    Dim tbl         As ListObject

    Set ws = Лист9
    Set tbl = ws.ListObjects("т_Протоколы")

    ws.Unprotect

    lLastRow = Range("т_Протоколы").row + Range("т_Протоколы").Rows.Count - 1
    a = 1

    ws.Cells(lLastRow, Range("т_Протоколы[id]").column).value = a

    ' Создание новой папки и гиперссылки
    Dim NewFolderPath As String
    If Len(Dir(ThisWorkbook.Path & "\2_Протоколы\", vbDirectory)) = 0 Then
        MkDir ThisWorkbook.Path & "\2_Протоколы\"
    End If

    ' Задаем путь для новой папки
    NewFolderPath = ThisWorkbook.Path & "\2_Протоколы\" & a

    ' Создаем новую папку, если она не существует
    If Len(Dir(NewFolderPath, vbDirectory)) = 0 Then
        MkDir NewFolderPath
    End If

    ' Добавляем гиперссылку на новую папку в столбец т_Схемы[id]
    '    ws.Cells(lLastRow, Range("т_Схемы[id]").Column).Hyperlinks.Add _
         '            Anchor:=Cells(lLastRow, Range("т_Схемы[id]").Column), _
         '            Address:=NewFolderPath
    ws.Hyperlinks.Add _
            Anchor:=ws.Cells(lLastRow, ws.Range("т_Протоколы[id]").column), _
            Address:=NewFolderPath

    Application.ScreenUpdating = True
End Sub

