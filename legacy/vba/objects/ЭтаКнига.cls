VERSION 1.0 CLASS
BEGIN
  MultiUse = -1  'True
END
Attribute VB_Name = "ЭтаКнига"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = True
Option Explicit
Private Sub Workbook_BeforeSave(ByVal SaveAsUI As Boolean, Cancel As Boolean)
    Application.ScreenUpdating = False
    On Error Resume Next
    ' Отключить все подключения перед сохранением
    Dim cn          As Object
    For Each cn In ThisWorkbook.Connections
        cn.OLEDBConnection.BackgroundQuery = False
    Next cn

    ' Снять защиту с листов перед сохранением
    Dim ws          As Worksheet
    For Each ws In ThisWorkbook.Worksheets
        If ws.ProtectContents Then
            ws.Unprotect
        End If
    Next ws
    On Error GoTo 0
    Application.ScreenUpdating = True
End Sub
Private Sub Workbook_SheetActivate(ByVal Sh As Object)
    Call RefreshRibbon
End Sub
Private Sub Workbook_AfterSave(ByVal Success As Boolean)
    Call RefreshRibbon
End Sub


