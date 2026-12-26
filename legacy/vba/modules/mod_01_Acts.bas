Attribute VB_Name = "mod_01_Acts"
Option Explicit

' =============================================================================
' ќ—Ќќ¬Ќќ… ћќƒ”Ћ№ ƒЋя —ќ«ƒјЌ»я ј “ќ¬
' —одержит главные функции создани€ актов и делегирует работу специализированным модул€м
' =============================================================================

Public Sub protect_Acts()
    ReadOptions
    Ћист3.Unprotect
    
    If Ќј—“–_блокировка_јктов = "да" Then
        ' –азблокируем весь лист перед настройкой
        Ћист3.Cells.Locked = False
        
        ' Ѕлокируем строки 1:2
        Ћист3.Rows("1:2").Locked = True
        
        ' Ѕлокируем столбцы по именам заголовков
        LockColumnsByHeader Ћист3, "т_Ѕаза_актов", Array("id", "»тоговый номер акта", "јвтоназвание работ")
        
        ' «ащищаем лист
        Ћист3.Protect DrawingObjects:=False, Contents:=True, Scenarios:= _
                False, AllowFormattingCells:=True, AllowFormattingColumns:=True, _
                AllowFormattingRows:=True, AllowInsertingColumns:=True, AllowInsertingRows _
                :=True, AllowInsertingHyperlinks:=True, AllowDeletingColumns:=True, _
                AllowDeletingRows:=True, AllowSorting:=True, AllowFiltering:=True, _
                AllowUsingPivotTables:=True
    End If
End Sub


Public Sub создание_выбранного_новый(control As IRibbonControl)
    создать_акты_новые "выбранный"
End Sub

Public Sub создание_всех_новый(control As IRibbonControl)
    создать_акты_новые "все"
End Sub

' =============================================================================
' ќ—Ќќ¬Ќјя ‘”Ќ ÷»я —ќ«ƒјЌ»я ј “ќ¬
' =============================================================================

Sub создать_акты_новые(Optional ByVal какиејкты—оздать As String)
    Dim WA As Object
    Dim ƒиапазонјктов As Range
    Dim iterations As Integer
    Dim нова€ѕапка As String
    Dim ѕапкаЎаблонов As String
    Dim типјкта As String
    Dim id_act As String
    Dim ‘лаг—оздани€ As String
    Dim row As Range
    Dim номер_по_пор€дку As Integer

    ' ѕроверка уникальности ID
    If Not CheckUniqueIDs() Then
        Exit Sub
    End If

    ' ѕроверка папки с шаблонами
    If Not CheckTemplatesFolder() Then
        Exit Sub
    End If

    ' »нициализаци€
    Call InitializeActCreation(WA, ƒиапазонјктов, iterations, нова€ѕапка, какиејкты—оздать)
    
    ' ќбновление данных
    Call UpdateDataBeforeActCreation
    
    ' —оздание актов
    номер_по_пор€дку = 1
    For Each row In ƒиапазонјктов.Rows
        If ProcessActRow(row, какиејкты—оздать, номер_по_пор€дку, нова€ѕапка, WA) Then
            номер_по_пор€дку = номер_по_пор€дку + 1
        End If
    Next row
    
    ' «авершение
    Call FinalizeActCreation(WA, нова€ѕапка)
End Sub

' =============================================================================
' ¬—ѕќћќ√ј“≈Ћ№Ќџ≈ ‘”Ќ ÷»» ƒЋя —ќ«ƒјЌ»я ј “ќ¬
' =============================================================================

' ѕроверка папки с шаблонами
Public Function CheckTemplatesFolder() As Boolean
    Dim ѕапкаЎаблонов As String
    
    ѕапкаЎаблонов = Replace(ThisWorkbook.fullName, ThisWorkbook.Name, "[Ўаблоны]\")
    If Dir(ѕапкаЎаблонов) = "" Then
        MsgBox "Ќе найдена папка [Ўаблоны]." & vbCrLf & vbCrLf _
                & "1) ѕапка [Ўаблоны] должна лежать р€дом с эксель-файлом программы. ѕроверьте, что вы корректно распаковали архив с программой." & vbCrLf & vbCrLf _
                & "2) ¬с€ папка с программой не должна лежать в облачной папке OneDrive." & vbCrLf & vbCrLf & "јкты не созданы." _
                , vbExclamation, "Ќе найдена папка [Ўаблоны]"
        CheckTemplatesFolder = False
    Else
        CheckTemplatesFolder = True
    End If
End Function

' »нициализаци€ создани€ актов
Public Sub InitializeActCreation(WA As Object, ƒиапазонјктов As Range, iterations As Integer, нова€ѕапка As String, какиејкты—оздать As String)
    ReadOptions ' «аписываем настройки в глобальные переменные
    
    Set WA = CreateObject("Word.Application")
    WA.visible = False
    
    ' ќпредел€ем диапазон актов дл€ создани€
    If какиејкты—оздать = "выбранный" Then
        Set ƒиапазонјктов = Range(Selection.Cells(1).row & ":" & Selection.Cells(Selection.Cells.Count).row)
        iterations = 1
    Else
        Set ƒиапазонјктов = Range("т_Ѕаза_актов")
        iterations = WorksheetFunction.CountIfs(Range("т_Ѕаза_актов[—оздать акт]"), "да", Range("т_Ѕаза_актов[“ип]"), "<>")
    End If
    
    нова€ѕапка = newFolderName & Application.PathSeparator
    Call Show_PrBar_Or_No(iterations * 1, "—оздаютс€ акты...")
End Sub

' ќбновление данных перед созданием актов
Public Sub UpdateDataBeforeActCreation()
    ќбновитьћатериалы
    ќбновитьјќќ 
    ‘ормулајвтоназвание–абот
    ”словное‘орматирование
    ќбновление√раниц
End Sub

' ќбработка строки акта
Public Function ProcessActRow(row As Range, какиејкты—оздать As String, номер_по_пор€дку As Integer, нова€ѕапка As String, WA As Object) As Boolean
    Dim типјкта As String
    Dim id_act As String
    Dim ‘лаг—оздани€ As String
    
    ' ѕроверка дат
    If CheckDatesRow(row) Then
        ProcessActRow = False
        Exit Function
    End If
    
    ' ќпределение флага создани€
    If какиејкты—оздать = "выбранный" Then
        ‘лаг—оздани€ = "да"
    Else
        ‘лаг—оздани€ = row.Cells(Range("т_Ѕаза_актов[—оздать акт]").column).value
    End If
    
    типјкта = row.Cells(Range("т_Ѕаза_актов[“ип]").column)
    
    If ‘лаг—оздани€ = "да" And типјкта <> "" Then
        id_act = row.Cells(Range("т_Ѕаза_актов[id]").column).value
        Call CreateActByType(типјкта, id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
        ProcessActRow = True
    Else
        ProcessActRow = False
    End If
End Function

' —оздание акта по типу
Public Sub CreateActByType(типјкта As String, id_act As String, номер_по_пор€дку As Integer, row As Range, нова€ѕапка As String, WA As Object)
    If InStr(типјкта, "јќ—–") > 0 Then
        Call —оздатьјктјќ—–(id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
    ElseIf InStr(типјкта, "јќќ ") > 0 Then
        Call —оздатьјктјќќ (id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
    ElseIf InStr(типјкта, "јќ√–ќ —") > 0 Then
        Call —оздатьјктјќ√–ќ —(id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
    ElseIf InStr(типјкта, "ј–ќќ —") > 0 Then
        Call —оздатьјктј–ќќ —(id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
    ElseIf InStr(типјкта, "јќ”—»“ќ") > 0 Then
        Call —оздатьјктјќ”—»“ќ(id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
    Else
        Call Ћюбойјкт(id_act, номер_по_пор€дку, row, нова€ѕапка, WA)
    End If
End Sub

' «авершение создани€ актов
Public Sub FinalizeActCreation(WA As Object, нова€ѕапка As String)
    If bShowBar Then Unload frmStatusBar
    WA.Quit False
    Shell "explorer.exe" & " " & нова€ѕапка, vbNormalFocus
End Sub





' =============================================================================
' ‘”Ќ ÷»» ѕ–ќ¬≈– » » ¬јЋ»ƒј÷»»
' =============================================================================

' ѕроверка уникальности всех ID в таблице актов
Function CheckUniqueIDs() As Boolean
    Dim idRange As Range
    Dim idCell As Range
    Dim idDict As Object
    Dim duplicateIDs As String
    Dim firstDuplicateCell As Range

    Set idRange = Range("т_Ѕаза_актов[id]")
    Set idDict = CreateObject("Scripting.Dictionary")

    ' ѕеребираем каждую €чейку в столбце "id"
    For Each idCell In idRange
        If Not idDict.Exists(idCell.value) Then
            idDict.Add idCell.value, 1
        Else
            If duplicateIDs = "" Then
                duplicateIDs = idCell.value
                Set firstDuplicateCell = idCell
            Else
                duplicateIDs = duplicateIDs & ", " & idCell.value
            End If
        End If
    Next idCell

    ' ≈сли найдены дубликаты, выводим сообщение
    If duplicateIDs <> "" Then
        Call MsgBox("ќбнаружены акты с одинаковыми id: " & duplicateIDs & vbNewLine & "Ќазначьте этим актам уникальные id.", vbOKOnly + vbCritical, "Ќайдены дубликаты id")
        firstDuplicateCell.Select
        CheckUniqueIDs = False
    Else
        CheckUniqueIDs = True
    End If
End Function

' =============================================================================
' ‘”Ќ ÷»» ƒЋя –јЅќ“џ — ѕ–»Ћќ∆≈Ќ»яћ»
' =============================================================================

' ‘ормирование сцепки приложений согласно пор€дку в настройках
Function —цепка_ѕриложений(tScemas As String, tProtocols As String, tMaterials As String) As String
    Dim tbl As ListObject
    Dim result As String
    Dim i As Long
    Dim docType As String
    Dim docValue As String

    result = ""

    ' ѕолучаем таблицу "т_ѕор€докѕојктам"
    On Error Resume Next
    Set tbl = ThisWorkbook.Sheets("Ќастройки").ListObjects("т_ѕор€докѕојктам")
    On Error GoTo 0

    ' ≈сли таблица не найдена или пуста, возвращаем пустую строку
    If tbl Is Nothing Or tbl.DataBodyRange Is Nothing Then
        —цепка_ѕриложений = ""
        Exit Function
    End If

    ' ѕроходим по строкам таблицы и собираем значени€ в нужном пор€дке
    For i = 1 To tbl.DataBodyRange.Rows.Count
        docType = tbl.DataBodyRange.Cells(i, 1).value

        ' ћаппинг типов документов на переданные значени€
        Select Case docType
            Case "»сполнительные схемы"
                docValue = tScemas
            Case "ѕротоколы испытаний"
                docValue = tProtocols
            Case "—ертификаты на материалы"
                docValue = tMaterials
            Case Else
                docValue = ""
        End Select

        ' ƒобавл€ем значение к результату, если оно не пустое
        If docValue <> "" Then
            If result <> "" Then
                result = result & "; " & docValue
            Else
                result = docValue
            End If
        End If
    Next i

    —цепка_ѕриложений = result
End Function


' =============================================================================
' ‘”Ќ ÷»» ƒЋя ѕќ»— ј ƒјЌЌџ’
' =============================================================================

' ѕоиск значени€ по пор€дку в таблице
Function Ќайтиѕор€док(название_листа As String, название_таблицы As String, искомое_значение As String, столбец_поиска As String, столбец_результата As String) As Variant
    Dim ws As Worksheet
    Dim найденный–€д As Long
    
    Set ws = ThisWorkbook.Sheets(название_листа)
    найденный–€д = Application.WorksheetFunction.Match(искомое_значение, ws.ListObjects(название_таблицы).ListColumns(столбец_поиска).DataBodyRange, 0)
    
    If Not IsError(найденный–€д) Then
        Ќайтиѕор€док = Application.WorksheetFunction.Index(ws.ListObjects(название_таблицы).ListColumns(столбец_результата).DataBodyRange, найденный–€д)
    End If
End Function

' ѕоиск значени€ в диапазоне по совпадению
Function Ќайти«начение(искомое_значение As Variant, название_диапазона_поиска As String, название_диапазона_результата As String) As Variant
    Dim диапазон_поиска As Range
    Dim диапазон_результата As Range
    Dim €чейка As Range
    Dim реальное_значение As Variant
    Dim смещение_столбцов As Long

    Set диапазон_поиска = Range(название_диапазона_поиска)
    Set диапазон_результата = Range(название_диапазона_результата)
    смещение_столбцов = диапазон_результата.column - диапазон_поиска.column

    ' ѕеребираем все €чейки в диапазоне поиска
    For Each €чейка In диапазон_поиска.Cells
        реальное_значение = €чейка.value

        ' ѕровер€ем совпадение значений с учетом типа данных
        If IsNumeric(искомое_значение) And IsNumeric(реальное_значение) Then
            If CDbl(реальное_значение) = CDbl(искомое_значение) Then
                Ќайти«начение = €чейка.Offset(0, смещение_столбцов).value
                Exit Function
            End If
        ElseIf CStr(реальное_значение) = CStr(искомое_значение) Then
            Ќайти«начение = €чейка.Offset(0, смещение_столбцов).value
            Exit Function
        End If
    Next €чейка

    Ќайти«начение = "«начение не найдено"
End Function






