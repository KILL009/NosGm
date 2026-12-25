using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Entity;
using System.Threading.Tasks;
using NosGm.DAL.EF;

namespace NosGm.DAL.DAO
{
    // Shared only by the opt-in activity DAOs. One transaction and no caller identity
    // publication until commit; no generic legacy DAO or external bulk provider.
    internal static class ActivityDaoBatch
    {
        internal static void Write<TDto, TEntity>(Func<NosGmContext> factory,
            Func<NosGmContext, DbSet<TEntity>> set, IEnumerable<TDto> values,
            Func<TDto, long> dtoKey, Func<TEntity, long> entityKey,
            Func<TDto, TEntity, bool> map, Action<TDto, long> publish,
            Func<TDto, TEntity, bool> sameOwner, bool insertOnly = false)
            where TDto : class where TEntity : class, new()
        {
            using var context = factory();
            using var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable);
            var pending = Prepare(set(context), values, dtoKey, map, sameOwner, insertOnly);
            context.SaveChanges();
            transaction.Commit();
            foreach (var (dto, entity) in pending) publish(dto, entityKey(entity));
        }

        internal static async Task WriteAsync<TDto, TEntity>(Func<NosGmContext> factory,
            Func<NosGmContext, DbSet<TEntity>> set, IEnumerable<TDto> values,
            Func<TDto, long> dtoKey, Func<TEntity, long> entityKey,
            Func<TDto, TEntity, bool> map, Action<TDto, long> publish,
            Func<TDto, TEntity, bool> sameOwner)
            where TDto : class where TEntity : class, new()
        {
            using var context = factory();
            using var transaction = context.Database.BeginTransaction(IsolationLevel.Serializable);
            var pending = Prepare(set(context), values, dtoKey, map, sameOwner, false);
            await context.SaveChangesAsync().ConfigureAwait(false);
            transaction.Commit();
            foreach (var (dto, entity) in pending) publish(dto, entityKey(entity));
        }

        private static List<(TDto Dto, TEntity Entity)> Prepare<TDto, TEntity>(
            DbSet<TEntity> set, IEnumerable<TDto> values, Func<TDto, long> dtoKey,
            Func<TDto, TEntity, bool> map, Func<TDto, TEntity, bool> sameOwner, bool insertOnly)
            where TDto : class where TEntity : class, new()
        {
            ArgumentNullException.ThrowIfNull(values);
            var pending = new List<(TDto, TEntity)>();
            var seenKeys = new HashSet<long>();
            var seenDtos = new HashSet<TDto>(ReferenceEqualityComparer.Instance);
            foreach (var dto in values)
            {
                if (dto == null || !seenDtos.Add(dto)) throw new InvalidOperationException("Invalid activity batch.");
                long key = dtoKey(dto);
                if (key < 0 || (key != 0 && (insertOnly || !seenKeys.Add(key))))
                    throw new InvalidOperationException("Invalid or repeated activity identity.");
                var entity = key == 0 ? new TEntity() : set.Find(key);
                if (entity == null || (key != 0 && sameOwner != null && !sameOwner(dto, entity)))
                    throw new InvalidOperationException("Activity identity does not match its owner.");
                if (!map(dto, entity)) throw new InvalidOperationException("Activity mapping failed.");
                if (key == 0) set.Add(entity);
                pending.Add((dto, entity));
            }
            return pending;
        }
    }
}
