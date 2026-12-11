Imports System
Imports System.Text

' CNPJ alfanumerico (IN RFB 2.229/2024): 12 posicoes [0-9A-Z] + 2 digitos verificadores numericos.
' DV pelo mesmo modulo 11 do CNPJ numerico, com valor do caractere = codigo ASCII - 48
' ("0".."9" = 0..9, "A" = 17 ... "Z" = 42); para CNPJ so de digitos o resultado e o mesmo de antes.
' Normalizacao (decisao): remove espaco, ponto, barra, virgula e hifen e converte para maiusculas;
' qualquer outro caractere torna o documento invalido. CPF continua so numerico.
Public Class ValidadorDocumento

    ' Documento como e gravado e comparado: sem mascara, maiusculas ("12.abc.345/01de-35" -> "12ABC34501DE35").
    ' Nao valida: caracteres fora do padrao permanecem (e ValidarCpfOuCnpj recusa).
    Public Shared Function Normalizar(ByVal doc As String) As String
        If doc Is Nothing Then Return ""
        Dim sb As New StringBuilder()
        For Each c As Char In doc.Trim()
            If c = " "c OrElse c = "."c OrElse c = "/"c OrElse c = ","c OrElse c = "-"c Then Continue For
            sb.Append(Char.ToUpperInvariant(c))
        Next
        Return sb.ToString()
    End Function

    ' Documento (ja normalizado ou nao) formado so por digitos: CPF ou CNPJ numerico.
    Public Shared Function EhNumerico(ByVal doc As String) As Boolean
        Dim d As String = Normalizar(doc)
        Return d.Length > 0 AndAlso SoDigitos(d)
    End Function

    Public Shared Function SomenteDigitos(ByVal doc As String) As String
        If doc Is Nothing Then Return ""
        Dim sb As New StringBuilder()
        For Each c As Char In doc
            If Char.IsDigit(c) Then sb.Append(c)
        Next
        Return sb.ToString()
    End Function

    Public Shared Function ParaNumero(ByVal doc As String) As Long
        Dim d As String = SomenteDigitos(doc)
        If d = "" Then Return 0
        Return CLng(d)
    End Function

    Public Shared Function ValidarCpf(ByVal doc As String) As Boolean
        Dim d As String = Normalizar(doc)
        If d.Length <> 11 Then Return False
        If Not SoDigitos(d) Then Return False
        If TodosIguais(d) Then Return False

        Dim soma As Integer = 0
        For i As Integer = 0 To 8
            soma += CInt(d.Substring(i, 1)) * (10 - i)
        Next
        Dim dv1 As Integer = (soma * 10) Mod 11
        If dv1 = 10 Then dv1 = 0
        If dv1 <> CInt(d.Substring(9, 1)) Then Return False

        soma = 0
        For i As Integer = 0 To 9
            soma += CInt(d.Substring(i, 1)) * (11 - i)
        Next
        Dim dv2 As Integer = (soma * 10) Mod 11
        If dv2 = 10 Then dv2 = 0
        Return dv2 = CInt(d.Substring(10, 1))
    End Function

    Public Shared Function ValidarCnpj(ByVal doc As String) As Boolean
        Dim d As String = Normalizar(doc)
        If d.Length <> 14 Then Return False
        If Not SoAlfanumerico(d.Substring(0, 12)) Then Return False
        If Not SoDigitos(d.Substring(12, 2)) Then Return False
        If TodosIguais(d) Then Return False

        Dim pesos1() As Integer = {5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2}
        Dim pesos2() As Integer = {6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2}

        Dim soma As Integer = 0
        For i As Integer = 0 To 11
            soma += ValorCaractere(d(i)) * pesos1(i)
        Next
        Dim resto As Integer = soma Mod 11
        Dim dv1 As Integer = If(resto < 2, 0, 11 - resto)
        If dv1 <> ValorCaractere(d(12)) Then Return False

        soma = 0
        For i As Integer = 0 To 12
            soma += ValorCaractere(d(i)) * pesos2(i)
        Next
        resto = soma Mod 11
        Dim dv2 As Integer = If(resto < 2, 0, 11 - resto)
        Return dv2 = ValorCaractere(d(13))
    End Function

    Public Shared Function ValidarCpfOuCnpj(ByVal doc As String) As Boolean
        Dim d As String = Normalizar(doc)
        If Not SoAlfanumerico(d) Then Return False   ' caractere fora do padrao: invalido (antes era ignorado)
        If d.Length = 11 Then Return ValidarCpf(d)
        If d.Length = 14 Then Return ValidarCnpj(d)
        Return False
    End Function

    ' Valor do caractere no calculo do DV (IN RFB 2.229/2024): codigo ASCII - 48.
    Private Shared Function ValorCaractere(ByVal c As Char) As Integer
        Return AscW(c) - 48
    End Function

    Private Shared Function SoDigitos(ByVal d As String) As Boolean
        For Each c As Char In d
            If c < "0"c OrElse c > "9"c Then Return False
        Next
        Return True
    End Function

    Private Shared Function SoAlfanumerico(ByVal d As String) As Boolean
        For Each c As Char In d
            If Not ((c >= "0"c AndAlso c <= "9"c) OrElse (c >= "A"c AndAlso c <= "Z"c)) Then Return False
        Next
        Return True
    End Function

    Private Shared Function TodosIguais(ByVal d As String) As Boolean
        For i As Integer = 1 To d.Length - 1
            If d(i) <> d(0) Then Return False
        Next
        Return True
    End Function

End Class
