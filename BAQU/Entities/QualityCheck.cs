namespace BAQU.Entities;

public class QualityCheck
{
    public int CheckId { get; set; }
    public string PersonName { get; set; } = "";
    public bool Archived { get; set; }
    public QualityCheckDetails QualityCheckDetails { get; set; } = null!;
    public int CheckTypeId { get; set; } = 3;
}

public class QualityCheckDetails : QualityCheck
{
    public int FRN { get; set; }
    public string BusinessName { get; set; } = "";
    public string ManagerName { get; set; } = "";
    public DateTime DateQCCreated { get; set; }
}
