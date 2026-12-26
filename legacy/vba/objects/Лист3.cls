VERSION 1.0 CLASS
BEGIN
  MultiUse = -1  'True
END
Attribute VB_Name = "Лист3"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = True
Option Explicit

Private Sub Worksheet_BeforeDoubleClick(ByVal Target As Range, Cancel As Boolean)
    Dim iRow, iCol  As Long
    If Target.Cells.Count > 1 Then Exit Sub

    If Intersect(Target, Range("т_База_актов[[СК Заказчика]:[Иное лицо 3]]")) Is Nothing Then
    Else
        fPeoples.show
    End If

    With Target
        Dim lLastRow As Long
        lLastRow = Cells(Rows.Count, 1).End(xlUp).row
        If lLastRow < 1 Then Exit Sub
        If .column = Range("т_База_актов[Материалы]").column And .row > 1 And .row <= lLastRow Then
            Call OpenForm
        End If
    End With

    If Intersect(Target, Range("т_База_актов[Исполнительные схемы]")) Is Nothing Then
    Else
        fSchemas.show
    End If

    If Intersect(Target, Range("т_База_актов[Результаты экспертиз, обследований, лабораторных и иных испытаний]")) Is Nothing Then
    Else
        fProtocols.show
    End If

    If Intersect(Target, Range("т_База_актов[АООК]")) Is Nothing Then
    Else
        If InStr(Cells(ActiveCell.row, Range("т_База_актов[Тип]").column).value, "АООК") > 0 Then
            fActs.show
        ElseIf InStr(Cells(ActiveCell.row, Range("т_База_актов[Тип]").column).value, "АОУСИТО") > 0 Then
            fActs.show
        Else
            Call MsgBox("Привязывать акты можно только к типу АООК или АОУСИТО." & Chr(10) & "Тип данного акта " & Cells(ActiveCell.row, Range("т_База_актов[Тип]").column).value & ".", vbOKOnly, "Неверный тип акта")
        End If
    End If

    If Intersect(Target, Range("т_База_актов[Выполнено в соответствии с]")) Is Nothing Then
    Else
        fSP.show
    End If
    
    If Intersect(Target, Range("т_База_актов[Проектная / рабочая документация]")) Is Nothing Then
    Else
        fProject.show
    End If


    Dim ActArray    As Variant
    Dim i           As Integer
    Dim found       As Boolean
    Dim тип_ячейка  As Range

    ' Массив значений
    ActArray = Array("АОСР", "АООК", "АОСР_старый", "АООК_старый", "АОГРОКС", "АРООКС", "АОУСИТО")
    ' Проверка наименования работ
    If Not Intersect(Target, Range("т_База_актов[Наименование работ]")) Is Nothing Then
        ' Получение значения из столбца "Тип"
        Set тип_ячейка = Cells(Target.row, Range("т_База_актов[Тип]").column)
        found = False

        ' Проверка значения на наличие в массиве
        For i = LBound(ActArray) To UBound(ActArray)
            If тип_ячейка.value = ActArray(i) Then
                found = True
                Exit For
            End If
        Next i

        ' Если значение не найдено в массиве, запуск формы
        If Not found Then
            On Error Resume Next
            fCustomActs.InitializeForm тип_ячейка.value
            fCustomActs.show
        End If
    End If


End Sub
Private Sub Worksheet_Activate()
    'УФ_материалы
    Call protect_Acts
End Sub

Sub OpenForm()
    ' Проверяем флаг изменения
    Dim wsСправочники As Worksheet
    Set wsСправочники = ThisWorkbook.Worksheets("Справочники")
    
    Dim changeFlag As String
    changeFlag = wsСправочники.Range("A1").value
    
    ' Если флаг установлен, обновляем вспомогательные таблицы
    If changeFlag = "Изменено" Then
        Call ОбновитьВспомогательныеТаблицы
        
        ' Сбрасываем флаг
        wsСправочники.Range("A1").value = vbNullString
    End If
    
    ' Открываем форму
    If ThisWorkbook.Names("НАСТР_ОКНО_МАТ").RefersToRange.value = "да" Then
        fMaterialsSmpl.show
    Else
        fMaterials.show
    End If
       

End Sub

