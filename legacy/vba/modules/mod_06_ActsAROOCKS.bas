Attribute VB_Name = "mod_06_ActsAROOCKS"
Option Explicit

' =============================================================================
' МОДУЛЬ ДЛЯ СОЗДАНИЯ АКТОВ АРООКС (Акты разборки ответственных конструкций)
' =============================================================================

' =============================================================================
' ОСНОВНАЯ ФУНКЦИЯ СОЗДАНИЯ АКТА АРООКС
' =============================================================================

Public Sub СоздатьАктАРООКС(id_act As String, номер_по_порядку As Integer, row As Range, новаяПапка As String, WA As Object)
    Dim actData As actData
    Dim WD As Object
    Dim Dict As Object
    
    ' Инициализация данных акта
    actData = InitializeActData(id_act, номер_по_порядку, row, новаяПапка, WA)
    
    ' Создание Word документа
    Set WD = CreateWordDocument(actData)
    If WD Is Nothing Then Exit Sub
    
    ' Создание словаря для данных
    Set Dict = CreateObject("Scripting.Dictionary")
    
    On Error GoTo errMsg
    
    ' Удаление лишних строк
    Call RemoveUnnecessaryRowsAROOCKS(WD, actData)
    
    ' Заполнение словаря данными
    Call FillAROOCKSData(Dict, actData)
    
    ' Заполнение закладок в документе
    Call FillBookmarks(WD, Dict, actData)
    
    ' Сохранение и закрытие документа
    Call SaveAndCloseDocument(WD, actData)
    
    Exit Sub
    
errMsg:
    Call HandleActCreationError(Err, actData.типАкта)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ УДАЛЕНИЯ ЛИШНИХ СТРОК В АРООКС
' =============================================================================

' Удаление лишних строк для АРООКС
Private Sub RemoveUnnecessaryRowsAROOCKS(WD As Object, actData As actData)
    ' Удаление строк подрядчика
    If actData.row.Cells(Range("т_База_актов[Подрядчик]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_Пд").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк иных лиц
    If actData.row.Cells(Range("т_База_актов[Иное лицо 1]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_И1").Range.Tables(1).Delete
        WD.bookmarks("ФИО_И1").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    If actData.row.Cells(Range("т_База_актов[Иное лицо 2]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_И2").Range.Tables(1).Delete
        WD.bookmarks("ФИО_И2").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    If actData.row.Cells(Range("т_База_актов[Иное лицо 3]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_И3").Range.Tables(1).Delete
        WD.bookmarks("ФИО_И3").Range.Tables(1).Delete
        On Error GoTo 0
    End If
    
    ' Удаление строк авторского надзора
    If actData.row.Cells(Range("т_База_актов[Авторский надзор]").column).value = "" Then
        On Error Resume Next
        WD.bookmarks("Должность_Пр").Range.Tables(1).Delete
        WD.bookmarks("ФИО_Пр").Range.Tables(1).Delete
        On Error GoTo 0
    End If
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ЗАПОЛНЕНИЯ ДАННЫХ АРООКС
' =============================================================================

' Заполнение словаря данными для АРООКС
Private Sub FillAROOCKSData(Dict As Object, actData As actData)
    Dim tAVK As String
    Dim tScemas As String
    Dim датаАкта As Date
    Dim наим_пр_докум As String
    
    ' Добавление основных данных
    Call AddBasicActData(Dict, actData)
    
    
    ' Добавление даты акта
    датаАкта = actData.row.Cells(Range("т_База_актов[Дата акта]").column).value
    If датаАкта > 0 Then
        Dict.Add "день_а", Format(датаАкта, "dd")
        Dict.Add "год_а", Format(датаАкта, "yyyy")
        Dict.Add "месяц_а", GetMonth(Month(датаАкта))
    Else
        Dict.Add "день_а", ""
        Dict.Add "год_а", ""
        Dict.Add "месяц_а", ""
    End If


    Dict.Add "Наим_пр_докум", НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[п2]")
    Dict.Add "выполнено_с", Combine_Values("; ", True, (actData.row.Cells(Range("т_База_актов[Выполнено в соответствии с]").column).value), НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[п6]"))
    
    ' Обработка приложений
    tScemas = НайтиЗначение(actData.id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Исп.схемы]")
    Dict.Add "Приложения", Replace(Combine_Values("; ", True, tScemas, actData.приложения_вручную), "; ", ";" & Chr(10))
    Dict.Add "Наименование_объекта_доп", Range("название_объекта").value & " " & Range("адрес_объекта").value
    
    ' Добавление данных о людях
    Call AddPeopleData(Dict, actData)
End Sub

' =============================================================================
' ФУНКЦИИ ДЛЯ ОБРАБОТКИ ПРИЛОЖЕНИЙ В АРООКС
' =============================================================================

' Получение данных о схемах для АРООКС
Private Function GetAROOCKSSchemasData(id_act As String) As String
    Dim tScemas As String
    
    tScemas = НайтиЗначение(id_act, "qВсеДанныеВАкт[id]", "qВсеДанныеВАкт[Исп.схемы]")
    
    GetAROOCKSSchemasData = tScemas
End Function

' Формирование приложений для АРООКС
Private Function FormatAROOCKSAttachments(schemasData As String, manualAttachments As String) As String
    FormatAROOCKSAttachments = Replace(Combine_Values("; ", True, schemasData, manualAttachments), "; ", ";" & Chr(10))
End Function

' =============================================================================
' ВСПОМОГАТЕЛЬНЫЕ ФУНКЦИИ ДЛЯ АРООКС
' =============================================================================

' Проверка необходимости создания реестров для АРООКС
Private Function ShouldCreateRegistriesAROOCKS(id_act As String) As Boolean
    ' В текущей реализации АРООКС не создает реестры
    ' Эта функция зарезервирована для будущих изменений
    ShouldCreateRegistriesAROOCKS = False
End Function

' Получение дополнительной информации об объекте для АРООКС
Private Function GetAROOCKSObjectInfo() As String
    GetAROOCKSObjectInfo = Range("название_объекта").value & " " & Range("адрес_объекта").value
End Function

' =============================================================================
' ФУНКЦИИ ДЛЯ ОБРАБОТКИ СПЕЦИФИЧНЫХ ДАННЫХ АРООКС
' =============================================================================

' Получение данных о выполнении работ для АРООКС
Private Function GetAROOCKSWorkExecutionData(actData As actData) As String
    Dim наим_пр_докум As String
    Dim выполнено_с As String
    
    наим_пр_докум = actData.row.Cells(Range("т_База_актов[Проектная / рабочая документация]").column).value
    выполнено_с = actData.row.Cells(Range("т_База_актов[Выполнено в соответствии с]").column).value
    
    GetAROOCKSWorkExecutionData = Combine_Values("; ", True, выполнено_с, наим_пр_докум)
End Function

