namespace RookHub.Api.Models;

/// <summary>
/// Gibt ein persönliches Repertoire für eine <see cref="Group"/> frei („Everyone" = alle Angemeldeten). Mitglieder dürfen
/// dasselbe wie Empfänger einer <see cref="RepertoireShare"/>; die gesicherten Videos des Besitzers gehen NICHT mit.
/// n:m zwischen Repertoire und Group (Composite PK). Wer Mitglied ist, wird bei jeder Anfrage neu gefragt.
/// </summary>
public class RepertoireGroupAccess
{
    public int RepertoireId { get; set; }
    public Repertoire? Repertoire { get; set; }

    public int GroupId { get; set; }
    public Group? Group { get; set; }
}
