using System;
using System.Collections.Generic;
using System.Linq;
using NosGm.Domain;

namespace NosGm.Core
{
    // Callers supply worn items only and retain their existing companion order.
    public static class CharacterListRow
    {
        public static string Fields(int slot, string name, string appearance, int characterClass,
            int level, int heroLevel, int jobLevel, Func<EquipmentType, int> itemAt,
            int hatDesign, IEnumerable<string> companions)
        {
            int skin = itemAt(EquipmentType.WeaponSkin);
            string gear = string.Join(".", new[] {
                itemAt(EquipmentType.Hat), itemAt(EquipmentType.Armor),
                skin >= 0 ? skin : itemAt(EquipmentType.MainWeapon),
                itemAt(EquipmentType.SecondaryWeapon), itemAt(EquipmentType.Mask),
                itemAt(EquipmentType.Fairy), itemAt(EquipmentType.CostumeSuit),
                itemAt(EquipmentType.CostumeHat)
            });
            string pets = string.Join(".", companions.Concat(Enumerable.Repeat("-1", 26)).Take(26));
            return $"{slot} {name} 0 {appearance} 0 {characterClass} {level} {heroLevel} {gear} {jobLevel}  1 1 {pets} {hatDesign} 0";
        }
    }
}
