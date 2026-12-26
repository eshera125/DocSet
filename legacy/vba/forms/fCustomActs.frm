VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fCustomActs 
   Caption         =   "Выберите акт"
   ClientHeight    =   8070
   ClientLeft      =   105
   ClientTop       =   420
   ClientWidth     =   14882
   OleObjectBlob   =   "fCustomActs.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fCustomActs"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False


'''''''''''''''''
Private Sub ComboBox1_Change()

    Dim i           As Integer
    Dim found       As Boolean
    Dim selectedValue As String

    found = False
    selectedValue = ComboBox1.value

    ' Проверка выбранного значения на наличие в массиве
    For i = LBound(STANDART_ACT_NAMES) To UBound(STANDART_ACT_NAMES)
        If selectedValue = STANDART_ACT_NAMES(i) Then
            found = True
            Exit For
        End If
    Next i

    ' Если значение найдено в массиве, закрываем форму
    If found Then
        Unload Me
        Cells(ActiveCell.row, Range("т_База_актов[Тип]").column).value = selectedValue
        Cells(ActiveCell.row, Range("т_База_актов[Наименование работ]").column).value = ""
    Else
        ' Действия, если значение не найдено
        Cells(ActiveCell.row, Range("т_База_актов[Тип]").column).value = selectedValue
        InitializeForm selectedValue
    End If

End Sub

Private Sub CommandButton1_Click()
    Dim nRow As Long, nCol As Long
    Dim Акт         As String
    Dim indexVal    As Long
    Dim id_act      As Variant
    Dim типАкта     As String
    Dim Таблица_ТипАкта     As String

    indexVal = ListBox1.ListIndex
    If indexVal = -1 Then
        Call MsgBox("Выберите Акт.", vbExclamation, "Ничего не выбрано")
        Exit Sub
    End If


    nRow = ActiveCell.row
    nCol = ActiveCell.column
    id_act = Me.ListBox1.value
    типАкта = Cells(nRow, Range("т_База_актов[Тип]").column).value
    Таблица_ТипАкта = "допакт_" & типАкта
    'ActiveCell = Me.ListBox1.Value & Me.ListBox1.List(Me.ListBox1.ListIndex, 2)
    Акт = "[" & Me.ListBox1.value & "]_" & Me.ListBox1.List(Me.ListBox1.ListIndex, 1)
    ActiveCell = Акт

    On Error Resume Next
    Cells(nRow, Range("т_База_актов[Дата акта]").column) = НайтиЗначение(id_act, Таблица_ТипАкта & "[id]", Таблица_ТипАкта & "[Дата_акта]")


    CommandButton2_Click
End Sub

Private Sub CommandButton2_Click()
    Unload Me
    ActiveCell.Offset(0, 1).Select
End Sub


Private Sub ListBox1_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    CommandButton1_Click
End Sub

Private Sub UserForm_Initialize()
    'arr = Range(ТипАкта).value
    'ListBox1.List = arr
    Load_STANDART_ACT_NAMES
    ComboBoxInit Cells(ActiveCell.row, Range("т_База_актов[Тип]").column).value
End Sub


Public Sub InitializeForm(типАкта As String)
    Me.Label1.Caption = типАкта & " — " & НайтиЗначение(типАкта, "т_ШаблоныАктов[Шифр]", "т_ШаблоныАктов[Название акта]")

    ' Получаем диапазон и массив данных
    Dim arr         As Variant
    Dim Таблица_ТипАкта         As String
    
    'arr = Range(ТипАкта).value
    
    Таблица_ТипАкта = "допакт_" & типАкта

    ' Проверяем на существование диапазона
    On Error Resume Next    ' Игнорируем ошибки на следующей строке
    arr = Range(Таблица_ТипАкта).value
    If Err.Number <> 0 Then
        'MsgBox "Диапазон " & ТипАкта & " не существует.", vbExclamation
        Exit Sub
    End If
    On Error GoTo 0    ' Включаем обработку ошибок обратно


    ' Определяем количество строк и столбцов
    Dim numRows As Long, numCols As Long
    If IsArray(arr) Then
        numRows = UBound(arr, 1)
        numCols = UBound(arr, 2)

        ' Настраиваем ListBox
        With Me.ListBox1
            .ColumnCount = numCols

            ' Пробуем настроить ширину столбцов на основе заголовков
            Dim colWidths As String
            colWidths = ""
            Dim i   As Integer

            For i = 1 To numCols
                ' Установим базовый размер на основе количества символов в заголовке
                Dim colWidth As Double
                colWidth = WorksheetFunction.Max(Len(Range(Таблица_ТипАкта).Cells(1, i).value), 7) * 10    ' базовый размер 10 на символ

                ' Добавляем ширину столбца в строку
                colWidths = colWidths & colWidth & ";"
            Next i

            ' Убираем последний символ ";"
            If Len(colWidths) > 0 Then colWidths = Left(colWidths, Len(colWidths) - 1)

            ' Устанавливаем ширину столбцов ListBox
            .ColumnWidths = colWidths

            ' Заполняем ListBox данными
            .List = arr


            Dim ws  As Worksheet
            Dim tbl As ListObject
            Dim header As ListColumn

            Set ws = ThisWorkbook.Sheets(типАкта)
            Set tbl = ws.ListObjects(Таблица_ТипАкта)

            ' Обход всех заголовков столбцов
            For Each header In tbl.ListColumns
                If InStr(1, LCase(header.Name), "дата") > 0 Then
                    '                    MsgBox header.Index
                    With Me.ListBox1
                        For i = 0 To .ListCount - 1
                            .List(i, header.Index - 1) = Format(.List(i, header.Index - 1), "DD.MM.YYYY")
                        Next
                    End With
                End If
            Next header
        End With

    Else
        MsgBox "Диапазон " & типАкта & " не содержит данных", vbExclamation
    End If

End Sub

Sub ComboBoxInit(selectedValue As Variant)
    Dim ws          As Worksheet
    Dim rng         As Range
    Dim cell        As Range

    ' Указываем рабочий лист, с которым будем работать
    Set ws = ThisWorkbook.Sheets("Настройки")    ' Замените на имя вашего листа
    ' Указываем диапазон, который будем использовать для ComboBox
    Set rng = ws.Range("т_ШаблоныАктов[Шифр]")

    ' Очищаем ComboBox перед заполнением
    ComboBox1.Clear

    ' Заполняем ComboBox значениями из диапазона
    For Each cell In rng
        If Not IsEmpty(cell.value) Then
            ComboBox1.AddItem cell.value
        End If
    Next cell

    ' Устанавливаем выбранный элемент на основе значения в ячейке A1
    'Dim selectedValue As Variant
    'selectedValue = ws.Range("A1").value

    ' Проверяем, существует ли значение в ComboBox и устанавливаем его как выбранное
    For i = 0 To ComboBox1.ListCount - 1
        If ComboBox1.List(i) = selectedValue Then
            ComboBox1.ListIndex = i
            Exit For
        End If
    Next i
End Sub
