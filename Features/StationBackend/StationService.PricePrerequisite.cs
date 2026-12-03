using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    private static Task DemandPurchasePriceAdjustmentAsync(StationSpecialPurchaseWrite request,StationStockDto stock)
    {
        // frmSpecialBuies.checkValues routes the user to frmChangePrices before the purchase.
        // The purchase itself must not silently change the value of existing stock.
        var difference=Money(stock.Quantity*(request.SalePrice-stock.SalePrice));
        if(stock.Quantity==0||stock.SalePrice==request.SalePrice)return Task.CompletedTask;
        throw new ApiException(4095,"يجب ترحيل فارق تغيير سعر بيع الكمية الموجودة أولاً، ثم تحديث المخزون وإعادة حفظ فاتورة الشراء.","priceChange",409)
        {Details=new{requiredOperation="/api/v1/station/documents/price-changes",request.MaterialId,quantity=stock.Quantity,previousPrice=stock.SalePrice,newPrice=request.SalePrice,differenceAmount=difference,request.SupplierAccountId,request.CurrencyId,stockVersion=stock.Version}};
    }
}
