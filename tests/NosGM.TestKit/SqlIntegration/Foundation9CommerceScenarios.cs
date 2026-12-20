#if NET11_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Data.Entity.Infrastructure;
using System.Linq;
using NosGm.DAL.DAO;
using NosGm.Data;
using NosGm.Data.Enums;

internal static partial class TradeSqlIntegration
{
    // Synthetic definitions only: neither shop purchases nor recipe crafting are executed.
    private const short CommerceIngredient = 23001;
    private const int CommerceScratchNpc = 23001;

    private static void SeedCommerce(DefinitionDaoScope scope, string marker, short amount)
    {
        Check(scope.Items.Insert(new ItemDTO { VNum = CommerceIngredient, Name = marker + "-ingredient" }) != null,
            "synthetic ingredient definition");
        var shop = new ShopDTO { MapNpcId = WorldNpcSpawn, Name = marker + "-shop", MenuType = 1, ShopType = 2 };
        Check(scope.Shops.Insert(shop) != null && shop.ShopId > 0, "shop generated identity");
        var item = new ShopItemDTO { ShopId = shop.ShopId, ItemVNum = DefinitionKey, Slot = 1,
            Rare = -1, Upgrade = 2, Color = 3, Type = 4 };
        Check(scope.ShopItems.Insert(item) != null && item.ShopItemId > 0, "shop item insert");
        var skill = new ShopSkillDTO { ShopId = shop.ShopId, SkillVNum = DefinitionKey, Slot = 2, Type = 3 };
        Check(scope.ShopSkills.Insert(skill) != null && skill.ShopSkillId > 0, "shop skill insert");

        var recipe = new RecipeDTO { ItemVNum = DefinitionKey, Amount = amount };
        Check(scope.Recipes.Insert(recipe) != null && recipe.RecipeId > 0, "recipe generated identity");
        var ingredient = new RecipeItemDTO { RecipeId = recipe.RecipeId, ItemVNum = CommerceIngredient, Amount = 3 };
        Check(scope.RecipeItems.Insert(ingredient) != null && ingredient.RecipeItemId > 0, "recipe ingredient identity");
        var npcList = new RecipeListDTO { RecipeId = recipe.RecipeId, MapNpcId = WorldNpcSpawn };
        var itemList = new RecipeListDTO { RecipeId = recipe.RecipeId, ItemVNum = CommerceIngredient };
        Check(scope.RecipeLists.Insert(npcList) != null && npcList.RecipeListId > 0, "NPC recipe list");
        Check(scope.RecipeLists.Insert(itemList) != null && itemList.RecipeListId > 0, "item recipe list");
    }

    private static void AssertCommerce(DefinitionDaoScope scope, string marker, short amount, bool updated)
    {
        var shop = scope.Shops.LoadByNpc(WorldNpcSpawn);
        Check(shop != null && shop.Name == marker + (updated ? "-shop-updated" : "-shop") &&
            shop.MenuType == 1 && shop.ShopType == 2, "scoped shop definition");
        Check(scope.Shops.LoadById(shop.ShopId)?.Name == shop.Name, "shop identity lookup");
        var item = scope.ShopItems.LoadByShopId(shop.ShopId).Single();
        Check(item.ItemVNum == DefinitionKey && item.Slot == 1 && item.Rare == -1 && item.Upgrade == 2 &&
            item.Color == 3 && item.Type == 4 &&
            scope.ShopItems.LoadById(item.ShopItemId)?.ShopId == shop.ShopId, "shop item fields");
        var skill = scope.ShopSkills.LoadByShopId(shop.ShopId).Single();
        Check(skill.SkillVNum == DefinitionKey && skill.Slot == 2 && skill.Type == 3, "shop skill fields");

        var recipe = scope.Recipes.LoadByItemVNum(DefinitionKey);
        Check(recipe != null && recipe.Amount == amount && scope.Recipes.LoadById(recipe.RecipeId)?.Amount == amount,
            "recipe output and identity");
        var ingredient = scope.RecipeItems.LoadByRecipe(recipe.RecipeId).Single();
        Check(ingredient.ItemVNum == CommerceIngredient && ingredient.Amount == 3 &&
            scope.RecipeItems.LoadById(ingredient.RecipeItemId)?.RecipeId == recipe.RecipeId &&
            scope.RecipeItems.LoadByRecipeAndItem(recipe.RecipeId, CommerceIngredient).Count() == 1,
            "recipe ingredient associations");
        var npcList = scope.RecipeLists.LoadByMapNpcId(WorldNpcSpawn).Single();
        var itemList = scope.RecipeLists.LoadByItemVNum(updated ? DefinitionKey : CommerceIngredient).Single();
        Check(npcList.RecipeId == recipe.RecipeId && npcList.ItemVNum == null &&
            itemList.RecipeId == recipe.RecipeId && itemList.MapNpcId == null &&
            scope.RecipeLists.LoadByRecipeId(recipe.RecipeId).Count() == 2 &&
            scope.RecipeLists.LoadById(itemList.RecipeListId)?.ItemVNum == itemList.ItemVNum,
            "nullable recipe list relationships");
        Check(scope.Shops.LoadAll().Count() == 1 && scope.ShopItems.LoadAll().Count() == 1 &&
            scope.ShopSkills.LoadAll().Count() == 1 && scope.Recipes.LoadAll().Count() == 1 &&
            scope.RecipeItems.LoadAll().Count() == 1 && scope.RecipeLists.LoadAll().Count() == 2,
            "catalog contains exactly the durable definition rows");
    }

    private static void RunFoundation9CommerceScenarios()
    {
        using var primary = new DefinitionDaoScope(CreateContext);
        using var secondary = new DefinitionDaoScope(CreateSecondaryDefinitionContext);
        SeedCommerce(primary, "primary", 2);
        SeedCommerce(secondary, "secondary", 5);
        AssertCommerce(primary, "primary", 2, false);
        AssertCommerce(secondary, "secondary", 5, false);
        var first = primary.Recipes.LoadByItemVNum(DefinitionKey);
        var second = secondary.Recipes.LoadByItemVNum(DefinitionKey);
        Equal(first.RecipeId, second.RecipeId, "same generated key in separate private catalogs");
        first.Amount = 99;
        Equal((short)2, primary.Recipes.LoadById(first.RecipeId).Amount, "recipe cache snapshot independent of caller");
        primary.Recipes.LoadAll().Single().Amount = 98;
        Equal((short)2, primary.Recipes.LoadById(first.RecipeId).Amount, "recipe full snapshot defensive copy");
        var recipeId = first.RecipeId;
        first.Amount = 7;
        primary.Recipes.Update(first);
        Equal((short)7, primary.Recipes.LoadAll().Single().Amount, "committed recipe update visible to full cache");
        Equal((short)5, secondary.Recipes.LoadById(recipeId).Amount, "recipe cache isolated from another catalog");
        // External SQL update is intentionally not visible in the same cache until invalidated.
        using (var context = CreateContext())
        {
            var entity = context.Recipe.Find(recipeId);
            entity.Amount = 8;
            context.SaveChanges();
        }
        Equal((short)7, primary.Recipes.LoadById(recipeId).Amount, "recipe cache stable until explicit invalidation");
        primary.InvalidateCaches();
        Equal((short)8, primary.Recipes.LoadById(recipeId).Amount, "recipe external update after invalidation");
        Check(primary.Recipes.Insert(new RecipeDTO { ItemVNum = short.MaxValue, Amount = 1 }) == null,
            "invalid recipe FK rejected");
        Check(primary.Recipes.LoadAll().Count() == 1 && primary.Recipes.LoadByItemVNum(short.MaxValue) == null,
            "failed recipe not published");
        try
        {
            primary.Recipes.Update(new RecipeDTO { ItemVNum = short.MaxValue, Amount = 1 });
            throw new InvalidOperationException("missing recipe update reported success");
        }
        catch (KeyNotFoundException) { }
        var list = primary.RecipeLists.LoadByItemVNum(CommerceIngredient).Single();
        list.ItemVNum = DefinitionKey;
        primary.RecipeLists.Update(list);
        Check(!primary.RecipeLists.LoadByItemVNum(CommerceIngredient).Any(), "recipe list update removes old link");
        Pass("Foundation 9 recipe cache snapshots, catalog isolation, update, invalidation and FK failure");

        var shop = primary.Shops.LoadByNpc(WorldNpcSpawn);
        shop.Name = "primary-shop-updated";
        Equal(SaveResult.Updated, primary.Shops.Update(ref shop), "shop update");
        var missing = new ShopDTO { ShopId = int.MaxValue, MapNpcId = WorldNpcSpawn };
        Equal(SaveResult.Error, primary.Shops.Update(ref missing), "missing shop update fails honestly");
        Check(primary.Shops.Insert(new ShopDTO { MapNpcId = WorldNpcSpawn, Name = "duplicate" }) == null,
            "duplicate shop returns no placeholder");
        Equal(DeleteResult.NotFound, primary.Shops.DeleteByNpcId(int.MaxValue), "absent shop delete");
        Equal(DeleteResult.NotFound, primary.ShopItems.DeleteById(int.MaxValue), "absent item delete");

        var validItem = new ShopItemDTO { ShopId = shop.ShopId, ItemVNum = CommerceIngredient, Slot = 5 };
        try
        {
            primary.ShopItems.Insert(new List<ShopItemDTO> { validItem,
                new ShopItemDTO { ShopId = shop.ShopId, ItemVNum = short.MaxValue, Slot = 6 } });
            throw new InvalidOperationException("invalid shop item batch reported success");
        }
        catch (DbUpdateException) { }
        Check(validItem.ShopItemId == 0 && primary.ShopItems.LoadByShopId(shop.ShopId).Count() == 1,
            "shop item FK rollback leaves original row and no published ID");
        try
        {
            primary.ShopSkills.Insert(new List<ShopSkillDTO> {
                new ShopSkillDTO { ShopId = shop.ShopId, SkillVNum = DefinitionKey, Slot = 5 },
                new ShopSkillDTO { ShopId = shop.ShopId, SkillVNum = short.MaxValue, Slot = 6 } });
            throw new InvalidOperationException("invalid shop skill batch reported success");
        }
        catch (DbUpdateException) { }
        Equal(1, primary.ShopSkills.LoadByShopId(shop.ShopId).Count(), "shop skill atomic FK rollback");
        Pass("Foundation 9 shop update, missing/duplicate results and atomic item/skill imports");

        Check(primary.MapNpcs.Insert(new MapNpcDTO { MapNpcId = CommerceScratchNpc, MapId = DefinitionKey,
            NpcVNum = WorldNpc, Name = "commerce scratch NPC" }) != null, "scratch NPC");
        try
        {
            primary.Shops.Insert(new List<ShopDTO> {
                new ShopDTO { MapNpcId = CommerceScratchNpc, Name = "scratch" },
                new ShopDTO { MapNpcId = int.MaxValue, Name = "invalid NPC" } });
            throw new InvalidOperationException("invalid shop batch reported success");
        }
        catch (DbUpdateException) { }
        Check(primary.Shops.LoadByNpc(CommerceScratchNpc) == null, "shop batch rollback");
        primary.Shops.Insert(new List<ShopDTO> { new ShopDTO { MapNpcId = CommerceScratchNpc, Name = "scratch" } });
        var scratch = primary.Shops.LoadByNpc(CommerceScratchNpc);
        Check(scratch != null, "valid shop batch");
        var scratchItem = new ShopItemDTO { ShopId = scratch.ShopId, ItemVNum = CommerceIngredient, Slot = 1 };
        var deletedItem = new ShopItemDTO { ShopId = scratch.ShopId, ItemVNum = DefinitionKey, Slot = 2 };
        primary.ShopItems.Insert(new List<ShopItemDTO> { scratchItem, deletedItem });
        Check(scratchItem.ShopItemId > 0 && deletedItem.ShopItemId > 0, "successful batch publishes identities");
        Equal(DeleteResult.Deleted, primary.ShopItems.DeleteById(deletedItem.ShopItemId), "item deletion");
        Equal(DeleteResult.NotFound, primary.ShopItems.DeleteById(deletedItem.ShopItemId), "item deletion idempotent absence");
        primary.ShopSkills.Insert(new List<ShopSkillDTO> {
            new ShopSkillDTO { ShopId = scratch.ShopId, SkillVNum = DefinitionKey, Slot = 1 } });
        Check(primary.ShopSkills.LoadByShopId(scratch.ShopId).Count() == 1, "valid skill batch");
        Equal(DeleteResult.Deleted, primary.Shops.DeleteByNpcId(CommerceScratchNpc), "shop and dependents deletion");
        Check(primary.Shops.LoadById(scratch.ShopId) == null &&
            !primary.ShopItems.LoadByShopId(scratch.ShopId).Any() &&
            !primary.ShopSkills.LoadByShopId(scratch.ShopId).Any(), "shop deletion removes dependent rows");

        var outcomes = Race<ShopDTO>(
            () => primary.Shops.Insert(new ShopDTO { MapNpcId = CommerceScratchNpc, Name = "race A" }),
            () => primary.Shops.Insert(new ShopDTO { MapNpcId = CommerceScratchNpc, Name = "race B" }));
        Equal(1, outcomes.Count(x => x != null), "only one concurrent shop insert succeeds");
        Equal(1, primary.Shops.LoadAll().Count(x => x.MapNpcId == CommerceScratchNpc), "one durable shop per NPC");
        Equal(DeleteResult.Deleted, primary.Shops.DeleteByNpcId(CommerceScratchNpc), "race scratch deletion");
        Equal(DeleteResult.Deleted, primary.MapNpcs.DeleteById(CommerceScratchNpc), "scratch NPC cleanup");
        Pass("Foundation 9 real FK rollback, successful bulk writes, dependent deletion and concurrent duplicate rejection");

        VerifyFoundation9CommerceScenarios();
        var retainedRecipe = secondary.Recipes;
        var retainedShop = secondary.Shops;
        secondary.Dispose();
        ExpectDisposed(() => retainedRecipe.LoadById(recipeId), "recipe cache disposed");
        ExpectDisposed(() => retainedShop.LoadAll().ToList(), "shop context factory disposed");
    }

    private static void VerifyFoundation9CommerceScenarios()
    {
        using var primary = new DefinitionDaoScope(CreateContext);
        using var secondary = new DefinitionDaoScope(CreateSecondaryDefinitionContext);
        AssertCommerce(primary, "primary", 8, true);
        AssertCommerce(secondary, "secondary", 5, false);
        Check(primary.Shops.LoadByNpc(CommerceScratchNpc) == null && !primary.MapNpcs.DoesNpcExist(CommerceScratchNpc) &&
            primary.Recipes.LoadByItemVNum(short.MaxValue) == null, "scratch and rejected definitions remain absent");
        Pass("Foundation 9 fresh scopes recover shops and recipes with cross-catalog isolation");
    }
}
#endif
