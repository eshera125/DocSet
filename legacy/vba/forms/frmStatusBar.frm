VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} frmStatusBar 
   Caption         =   "Выполнение..."
   ClientHeight    =   390
   ClientLeft      =   42
   ClientTop       =   434
   ClientWidth     =   4025
   OleObjectBlob   =   "frmStatusBar.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "frmStatusBar"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False

'---------------------------------------------------------------------------------------
' Module    : frmStatusBar
' Author    : The_Prist (Щербаков Дмитрий)
' Purpose   : Отображает информацию о прогрессе выполнения операции
'            (только если в обрабатываемом диапазоне более 300 строк)
'---------------------------------------------------------------------------------------

Private Sub UserForm_Initialize()
    FrameProgress.Width = 1
    lblPercentBlack.Caption = "0%"
End Sub
