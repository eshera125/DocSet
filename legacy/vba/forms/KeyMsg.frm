VERSION 5.00
Begin {C62A69F0-16DC-11CE-9E98-00AA00574A4F} KeyMsg 
   Caption         =   "Активация программы"
   ClientHeight    =   4455
   ClientLeft      =   105
   ClientTop       =   448
   ClientWidth     =   8281.001
   OleObjectBlob   =   "KeyMsg.frx":0000
   StartUpPosition =   1  'CenterOwner
End
Attribute VB_Name = "KeyMsg"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = True
Attribute VB_Exposed = False


Option Explicit

Private Sub CommandButton1_Click()
    With Me.TextBox1
        .SelStart = 0
        .SelLength = Len(.Text)
        .Copy
    End With
    'Unload Me
End Sub

Private Sub CommandButton2_Click()
    ActiveWorkbook.FollowHyperlink Address:="https://agenerator.ru/product/ag-subscr/?computer1=" & GenerateSerialNumber(GetHDSN4PrimaryHD)
End Sub


Private Sub UserForm_Initialize()
    TextBox1 = GenerateSerialNumber(GetHDSN4PrimaryHD)
    With Me.TextBox1
        .SelStart = 0
        .SelLength = Len(.Text)
        .Copy
    End With
End Sub

Private Sub TextBox1_KeyDown _
(ByVal KeyCode As MSForms.ReturnInteger, ByVal Shift As Integer)
 
    KeyCode = 0
    
End Sub


Private Sub UserForm_Terminate()
    ThisWorkbook.Close SaveChanges:=False
    Application.Quit
End Sub
