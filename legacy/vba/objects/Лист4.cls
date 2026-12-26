VERSION 1.0 CLASS
BEGIN
  MultiUse = -1  'True
END
Attribute VB_Name = "Лист4"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = True
Option Explicit

Private Sub Worksheet_Activate()
    'УФ_материалы
    Call protect_Materials
End Sub

'Private Sub Worksheet_Deactivate()
'    'Call refreshDataTemp
'     Call ОбновитьВспомогательныеТаблицы
'End Sub
'=================

Private Sub Worksheet_Change(ByVal Target As Range)
    ' Проверяем, что изменения произошли в нужной области (например, в столбцах A:C)
    If Not Intersect(Target, Me.Range("A:XX")) Is Nothing Then
        ' Записываем флаг изменения в ячейку C1 листа "Справочники"
        Dim wsСправочники As Worksheet
        Set wsСправочники = ThisWorkbook.Worksheets("Справочники")
        
        ' Устанавливаем флаг изменения
        wsСправочники.Range("A1").value = "Изменено"
    End If
End Sub
