VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} fGraphWorks 
   Caption         =   "Работы из графика"
   ClientHeight    =   9555.001
   ClientLeft      =   105
   ClientTop       =   448
   ClientWidth     =   15302
   OleObjectBlob   =   "fGraphWorks.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "fGraphWorks"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False

' Функция для добавления одной работы в базу актов
Private Function AddWorkToActs(id As Variant, workName As String, Уровень1 As String, _
                            едИзм As String, Объем As String, startDate As Variant, _
                            endDate As Variant) As Boolean
    On Error GoTo ErrorHandler
    
    ' Находим последнюю строку в таблице т_База_актов
    Dim lastRow As Long
    lastRow = Range("т_База_актов").Rows.Count + Range("т_База_актов").row - 1
    
    ' Выбираем ячейку в колонке "Наименование работ" последней строки
    Cells(lastRow, Range("т_База_актов[Наименование работ]").column).Select
    
    ' Вызываем функцию добавления строки
    добавить_строку_в_базу_актов
    
    ' Заполняем данные в новой строке
    With ActiveSheet
        .Cells(Selection.row, Range("т_База_актов[id графика]").column).value = id
        .Cells(Selection.row, Range("т_База_актов[Наименование работ]").column).value = workName
        .Cells(Selection.row, Range("т_База_актов[Дата начала]").column).value = startDate
        .Cells(Selection.row, Range("т_База_актов[Дата окончания]").column).value = endDate
        .Cells(Selection.row, Range("т_База_актов[Дата акта]").column).value = endDate
        .Cells(Selection.row, Range("т_База_актов[Тип]").column).value = "АОСР"
        .Cells(Selection.row, Range("т_База_актов[Уровень1]").column).value = Уровень1
        .Cells(Selection.row, Range("т_База_актов[Объём]").column).value = Объем
        .Cells(Selection.row, Range("т_База_актов[Ед.изм.]").column).value = едИзм
    End With
    
    AddWorkToActs = True
    Exit Function
    
ErrorHandler:
    AddWorkToActs = False
End Function

Private Sub ComboBox1_Change()
    ' При изменении значения в ComboBox обновляем данные
    init
End Sub

Private Sub CommandButton1_Click()
    ' Проверяем, что строка выбрана
    If ListBox1.ListIndex = -1 Then
        MsgBox "Пожалуйста, выберите строку для переноса", vbExclamation
        Exit Sub
    End If
    
    ' Получаем данные из выбранной строки
    Dim selectedRow As Long
    selectedRow = ListBox1.ListIndex
    
    ' Сохраняем текущие значения во временные переменные
    Dim id As Variant
    Dim workName As String
    Dim Уровень1 As String
    Dim едИзм As String
    Dim Объем As String
    Dim startDate As Variant
    Dim endDate As Variant
    
    Уровень1 = ListBox1.List(selectedRow, 2)     ' Колонка уровень (подзаголовок)
    workName = ListBox1.List(selectedRow, 3)     ' Колонка Наименование работ
    едИзм = ListBox1.List(selectedRow, 5)        ' Колонка единицы измерения
    Объем = ListBox1.List(selectedRow, 4)        ' Колонка Объём
    startDate = ListBox1.List(selectedRow, 6)     ' Колонка Начало
    endDate = ListBox1.List(selectedRow, 7)       ' Колонка Окончание
    id = ListBox1.List(selectedRow, 9)           ' Колонка ID
    
    ' Добавляем работу в базу актов
    If AddWorkToActs(id, workName, Уровень1, едИзм, Объем, startDate, endDate) Then
        'MsgBox "Данные успешно перенесены!", vbInformation
        Call init
        
    Else
        MsgBox "Произошла ошибка при добавлении работы!", vbCritical
    End If
End Sub

' Добавляем новую кнопку для пакетного добавления завершенных работ
Private Sub CommandButton4_Click()
    Dim i As Long
    Dim addedCount As Long
    Dim status As String
    
    addedCount = 0
    
    ' Проходим по всем строкам ListBox
    For i = 0 To ListBox1.ListCount - 1
        status = ListBox1.List(i, 1) ' Статус находится в первой колонке
        
        If status = "Завершена" Then
            ' Получаем данные из строки
            Dim id As Variant
            Dim workName As String
            Dim Уровень1 As String
            Dim едИзм As String
            Dim Объем As String
            Dim startDate As Variant
            Dim endDate As Variant
            
            Уровень1 = ListBox1.List(i, 2)
            workName = ListBox1.List(i, 3)
            едИзм = ListBox1.List(i, 5)
            Объем = ListBox1.List(i, 4)
            startDate = ListBox1.List(i, 6)
            endDate = ListBox1.List(i, 7)
            id = ListBox1.List(i, 9)
            
            ' Добавляем работу в базу актов
            If AddWorkToActs(id, workName, Уровень1, едИзм, Объем, startDate, endDate) Then
                addedCount = addedCount + 1
            End If
        End If
    Next i
    
    If addedCount > 0 Then
        'MsgBox "Успешно добавлено " & addedCount & " завершенных работ!", vbInformation
        Unload Me
    Else
        MsgBox "Нет завершенных работ для добавления", vbInformation
    End If
End Sub

Private Sub CommandButton2_Click()
    ' Просто выгружаем форму
    Unload Me
End Sub

Private Sub CommandButton3_Click()
    Call init
End Sub

Private Sub ListBox1_DblClick(ByVal Cancel As MSForms.ReturnBoolean)
    CommandButton1_Click
End Sub

Private Sub UserForm_Initialize()
    On Error Resume Next
    Dim testRange As Range
    
    ' Проверяем существование таблиц
    Set testRange = Range("т_База_актов")
    If testRange Is Nothing Then
        MsgBox "Таблица 'т_База_актов' не найдена!", vbCritical
        Exit Sub
    End If
    
    Set testRange = Range("ГрафикИтог")
    If testRange Is Nothing Then
        MsgBox "Таблица 'ГрафикИтог' не найдена!", vbCritical
        Exit Sub
    End If
    
    On Error GoTo 0
    
    ' Заполняем ComboBox уникальными значениями
    FillComboBox
    ' Инициализируем данные
    init
End Sub

' Функция заполнения ComboBox уникальными значениями
Private Sub FillComboBox()
    Dim Dict As Object
    Dim arr As Variant
    Dim i As Long
    
    ' Создаем словарь для хранения уникальных значений
    Set Dict = CreateObject("Scripting.Dictionary")
    
    ' Получаем данные из диапазона
    arr = Range("ГрафикИтог").value
    
    ' Добавляем пустое значение для отображения всех записей
    Dict.Add "[Все]", "[Все]"
    
    ' Собираем уникальные значения из первого столбца (Item)
    For i = 1 To UBound(arr)
        If Not Dict.Exists(arr(i, 1)) And Not IsEmpty(arr(i, 1)) Then
            Dict.Add arr(i, 1), arr(i, 1)
        End If
    Next i
    
    ' Очищаем ComboBox
    ComboBox1.Clear
    
    ' Заполняем ComboBox уникальными значениями
    For i = 0 To Dict.Count - 1
        ComboBox1.AddItem Dict.Items()(i)
    Next i
    
    ' Устанавливаем значение по умолчанию
    ComboBox1.value = "[Все]"
End Sub

Sub init()
    ' Отключаем обновление экрана для быстродействия
    Application.ScreenUpdating = False
    
    ' Обновляем данные
    Call ОбновитьГрафик
    
    ' Получаем данные
    Dim arr As Variant
    Dim filteredArr() As Variant
    Dim rowCount As Long
    Dim i As Long
    
    arr = Range("ГрафикИтог").value
    
    ' Если выбрано значение "[Все]" или ComboBox пустой, показываем все данные
    If ComboBox1.value = "[Все]" Or ComboBox1.value = "" Then
        ListBox1.List = arr
    Else
        ' Подсчитываем количество строк для фильтрованного массива
        rowCount = 0
        For i = 1 To UBound(arr)
            If arr(i, 1) = ComboBox1.value Then
                rowCount = rowCount + 1
            End If
        Next i
        
        ' Если есть отфильтрованные строки
        If rowCount > 0 Then
            ' Создаем массив для отфильтрованных данных
            ReDim filteredArr(1 To rowCount, 1 To UBound(arr, 2))
            
            ' Заполняем отфильтрованный массив
            rowCount = 1
            For i = 1 To UBound(arr)
                If arr(i, 1) = ComboBox1.value Then
                    ' Копируем всю строку
                    Dim j As Long
                    For j = 1 To UBound(arr, 2)
                        filteredArr(rowCount, j) = arr(i, j)
                    Next j
                    rowCount = rowCount + 1
                End If
            Next i
            
            ' Заполняем ListBox отфильтрованными данными
            ListBox1.List = filteredArr
        Else
            ' Если нет данных после фильтрации, очищаем ListBox
            ListBox1.Clear
        End If
    End If
    
    ' Включаем обновление экрана
    Application.ScreenUpdating = True
End Sub

Sub ОбновитьГрафик()
    Dim cn          As Object
    ThisWorkbook.Queries.FastCombine = True
    For Each cn In ThisWorkbook.Connections
        If cn = "Запрос — ГрафикИтог" Then cn.Refresh
    Next cn
End Sub

Private Sub UserForm_QueryClose(Cancel As Integer, CloseMode As Integer)
    ' CloseMode = 0 - пользователь нажал крестик или Alt+F4
    ' CloseMode = 1 - код закрывает форму программно

    'If CloseMode = 0 Then

    ' Отменяем стандартное закрытие
    'Cancel = True
    ' Скрываем форму
    Me.Hide

    ' Выполняем нужные команды
    Call ОбновитьГрафик

    ' Если нужно действительно выгрузить форму из памяти
    Unload Me
    'End If
End Sub




