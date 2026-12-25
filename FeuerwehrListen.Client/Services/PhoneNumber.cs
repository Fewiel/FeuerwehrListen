namespace FeuerwehrListen.Client.Services;

/// <summary>Telefonnummern aus den Fuehrungshilfen fuer "tel:"-Links aufbereiten.</summary>
public static class PhoneNumber
{
    /// <summary>
    /// Waehlbare Form einer Nummer: nur Ziffern und ein fuehrendes Plus. Steht ein Plus davor,
    /// faellt eine eingeklammerte Ausweichvorwahl weg - "+49 (0) 2543 1234" waehlt sonst
    /// "+49025431234" und damit eine Nummer, die es nicht gibt. Ohne Plus bleiben die Ziffern
    /// stehen, denn dort steht in der Klammer die Ortsvorwahl selbst, z. B. "(02543) 1234".
    /// </summary>
    public static string Dial(string? number)
    {
        var text = (number ?? "").Trim();
        if (text.StartsWith('+'))
        {
            while (text.IndexOf('(') is var open and >= 0 && text.IndexOf(')', open) is var close and > 0)
                text = text.Remove(open, close - open + 1);
        }
        var digits = text.Where(c => char.IsAsciiDigit(c) || c == '+').ToArray();
        // Ein Plus gilt nur ganz vorne.
        var plus = digits.Length > 0 && digits[0] == '+';
        return (plus ? "+" : "") + new string(digits.Where(char.IsAsciiDigit).ToArray());
    }
}
