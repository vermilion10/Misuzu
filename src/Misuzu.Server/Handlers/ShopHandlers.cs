using Campus.Common.Proto.Client.Api;
using Google.Protobuf.WellKnownTypes;
using Misuzu.Server.Daily;

namespace Misuzu.Server.Handlers;

public static class ShopHandlers
{
    public static void Register(GrpcDispatcher dispatcher, Shop shop)
    {
        dispatcher.Map<Empty>("/client.api.Shop/Top", (_, tx) => shop.Top(tx));
        dispatcher.Map<ShopListItemsRequest>("/client.api.Shop/ListItems", (request, tx) => shop.List(tx, request.ShopId));
        dispatcher.Map<ShopPurchaseRequest>("/client.api.Shop/Purchase", (request, tx) => shop.Purchase(tx, request.ShopItemId));
        dispatcher.Map<ShopCheckPurchaseJewelRequest>("/client.api.Shop/CheckPurchaseJewel", (_, _) => Shop.RefusePayment());
        dispatcher.Map<ShopRegisterPurchaseTransactionRequest>("/client.api.Shop/RegisterPurchaseTransaction", (_, _) => throw Shop.PaymentRefused("RegisterPurchaseTransaction"));
        dispatcher.Map<ShopRegisterDelayPurchaseTransactionRequest>("/client.api.Shop/RegisterDelayPurchaseTransaction", (_, _) => throw Shop.PaymentRefused("RegisterDelayPurchaseTransaction"));
        dispatcher.Map<ShopPurchaseJewelRequest>("/client.api.Shop/PurchaseJewel", (_, _) => throw Shop.PaymentRefused("PurchaseJewel"));
        dispatcher.Map<ShopRecoverPurchaseJewelRequest>("/client.api.Shop/RecoverPurchaseJewel", (_, _) => throw Shop.RecoveryRefused());
    }
}
