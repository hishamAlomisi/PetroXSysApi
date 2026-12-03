namespace PetroX.Inventory
{
    internal static class TankTransferSql
    {
        internal const string List = @"
SELECT m.id, m.operationID, m.movementDate, m.tankID AS sourceTankId, m.relatedTankID AS targetTankId,
       m.quantityLiters, s.tankName AS sourceName, t.tankName AS targetName, a.materialName
FROM dbo.tblStation_TankMovements m
JOIN dbo.tblStation_TankMovements n ON n.operationID=m.operationID AND n.tankID=m.relatedTankID
    AND n.relatedTankID=m.tankID AND n.direction=1 AND n.quantityLiters=m.quantityLiters
    AND n.materialID=m.materialID AND n.movementMethod=N'تفريغ من خزان آخر'
JOIN dbo.tblStation_Tanks s ON s.id=m.tankID
JOIN dbo.tblStation_Tanks t ON t.id=m.relatedTankID
JOIN dbo.tblMaterials a ON a.id=m.materialID
WHERE m.direction=-1 AND m.movementMethod=N'تفريغ إلى خزان آخر'";

        // Called inside the caller's transaction. Lock both halves and reconcile the
        // ledger and tank balances together, including transfers saved by older clients.
        internal const string Change = @"
SET XACT_ABORT ON;
DECLARE @op uniqueidentifier, @src bigint, @dst bigint, @qty decimal(18,3), @when datetime2(3), @other bigint;
SELECT @op=operationID,@src=tankID,@dst=relatedTankID,@qty=quantityLiters,@when=movementDate
FROM dbo.tblStation_TankMovements WITH(UPDLOCK,HOLDLOCK)
WHERE id=@id AND direction=-1 AND movementMethod=N'تفريغ إلى خزان آخر';
SELECT @other=id FROM dbo.tblStation_TankMovements WITH(UPDLOCK,HOLDLOCK)
WHERE operationID=@op AND tankID=@dst AND relatedTankID=@src AND direction=1
AND quantityLiters=@qty AND movementDate=@when AND movementMethod=N'تفريغ من خزان آخر';
IF @other IS NULL OR @src<>@expectedSource OR @dst<>@expectedTarget OR @qty<>@expectedQuantity
    BEGIN RAISERROR(N'تغير سجل التفريغ. حدّث السجلات ثم أعد المحاولة.',16,1); RETURN; END;
IF @remove=0 AND (@source=@target OR @quantity<=0)
    BEGIN RAISERROR(N'اختر خزانين مختلفين وكمية موجبة.',16,1); RETURN; END;
DECLARE @tanks TABLE(id bigint PRIMARY KEY, material bigint, capacity decimal(18,3), delta decimal(19,3));
INSERT @tanks SELECT t.id,t.materialID,t.capacityLiters,
    CASE WHEN t.id=@src THEN @qty ELSE 0 END - CASE WHEN t.id=@dst THEN @qty ELSE 0 END
    + CASE WHEN @remove=0 AND t.id=@target THEN @quantity ELSE 0 END
    - CASE WHEN @remove=0 AND t.id=@source THEN @quantity ELSE 0 END
FROM dbo.tblStation_Tanks t WITH(UPDLOCK,HOLDLOCK) WHERE t.id IN (@src,@dst,@source,@target);
IF @remove=0 AND NOT EXISTS(SELECT 1 FROM @tanks s JOIN @tanks t ON s.material=t.material WHERE s.id=@source AND t.id=@target)
    BEGIN RAISERROR(N'يجب أن يحتوي خزان المصدر والهدف على المادة نفسها.',16,1); RETURN; END;
IF @remove=1 DELETE FROM dbo.tblStation_TankMovements WHERE id IN (@id,@other);
ELSE UPDATE dbo.tblStation_TankMovements SET
    tankID=CASE WHEN id=@id THEN @source ELSE @target END,
    relatedTankID=CASE WHEN id=@id THEN @target ELSE @source END,
    materialID=(SELECT material FROM @tanks WHERE id=@source),quantityLiters=@quantity
    WHERE id IN (@id,@other);
IF EXISTS(SELECT 1 FROM dbo.tblStation_TankMovements h JOIN @tanks t ON t.id=h.tankID
    CROSS APPLY (SELECT SUM(m.direction*m.quantityLiters) AS balance FROM dbo.tblStation_TankMovements m WITH(UPDLOCK,HOLDLOCK)
      WHERE m.tankID=h.tankID AND (m.movementDate<h.movementDate OR (m.movementDate=h.movementDate AND m.id<=h.id))) b
    WHERE h.movementDate>=@when AND ((t.delta<0 AND b.balance<0) OR (t.delta>0 AND b.balance>t.capacity)))
    BEGIN RAISERROR(N'يتعارض التعديل مع رصيد الخزان أو سعته عند إحدى الحركات التالية.',16,1); RETURN; END;
UPDATE t SET availableLiters=COALESCE(b.balance,0),UpdatedAt=GETDATE()
FROM dbo.tblStation_Tanks t JOIN @tanks x ON x.id=t.id
OUTER APPLY(SELECT SUM(m.direction*m.quantityLiters) balance FROM dbo.tblStation_TankMovements m WHERE m.tankID=t.id) b;";
    }
}