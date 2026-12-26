Attribute VB_Name = "mCustomProgressBarModule"
'---------------------------------------------------------------------------------------
' Author    : The_Prist(Щербаков Дмитрий)
'             WebMoney - R298726502453; Яндекс.Деньги - 41001332272872
'             http://www.excel-vba.ru
' Purpose   : Процедура вывода информации о прогрессе выполнения
'---------------------------------------------------------------------------------------
Option Explicit
Public bShowBar As Boolean
'переменные для отслеживания текущего прогресса выполнения
Public dblProgressWidth As Double, dblStep As Double, dblPercent As Double
'процедура обновления формы в зависимости от текущего прогресса выполнения
Sub MyProgresBar(Optional sUfCaption As String)
    dblProgressWidth = dblProgressWidth + dblStep
    frmStatusBar.FrameProgress.Width = dblProgressWidth
    If dblProgressWidth > dblPercent Then
        dblPercent = dblPercent + dblStep
        frmStatusBar.lblPercentWhite.Caption = Format(dblPercent / frmStatusBar.FramePrgBar.Width, "0%")
        frmStatusBar.lblPercentBlack.Caption = frmStatusBar.lblPercentWhite.Caption
        frmStatusBar.Caption = sUfCaption
        frmStatusBar.Repaint
        DoEvents
    End If
End Sub
Function Show_PrBar_Or_No(lCnt As Long, Optional sUfCaption As String = "Выполнение...")
    'прогресс-бар будем показывать только если в цикле больше 10 итераций
    bShowBar = (lCnt > 0)
    If bShowBar = False Then Exit Function
    
    frmStatusBar.Caption = sUfCaption
    dblStep = frmStatusBar.FramePrgBar.Width / lCnt
    frmStatusBar.lblPercentWhite.Left = 96
    frmStatusBar.lblPercentBlack.Left = frmStatusBar.lblPercentWhite.Left
    
    frmStatusBar.show 0
    dblPercent = 0
    dblProgressWidth = 0
End Function
