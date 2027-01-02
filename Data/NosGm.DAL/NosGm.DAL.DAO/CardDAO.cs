using NosGm.Core;
using NosGm.DAL.EF;
#if !NET11_0_OR_GREATER
using NosGm.DAL.EF.Helpers;
#endif
using NosGm.DAL.Interface;
using NosGm.Data;
using NosGm.Data.Enums;
using NosGm.Mapper.Mappers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace NosGm.DAL.DAO
{
    public class CardDAO : ICardDAO
#if NET11_0_OR_GREATER
        , IDisposable
#endif
    {
#if NET11_0_OR_GREATER
        private readonly Func<NosGmContext> _createContext;
        private readonly DefinitionCacheLifetime<CardDTO> _definitions;
        private ICacheService<short, CardDTO> _cache => _definitions.Cache;
        private object _loadLock => _definitions.SyncRoot;
        private int _isFullyLoaded;

        // A single scope owns this definition cache for one fixed database. Each
        // factory call must return a new owned context for that database.
        public CardDAO(Func<NosGmContext> createContext)
        {
            _createContext = createContext ?? throw new ArgumentNullException(nameof(createContext));
            _definitions = new DefinitionCacheLifetime<CardDTO>(dto => dto.Clone());
        }

        private NosGmContext CreateContext() => _createContext();

        // Required after changes made outside the owning DAO scope.
        public void InvalidateCache()
        {
            using var operation = _definitions.Enter();
            Volatile.Write(ref _isFullyLoaded, 0);
            _cache.Clear();
        }

        public void Dispose() => _definitions.Dispose();
#else
        private static readonly ICacheService<short, CardDTO> _cache = new NosGm.DAL.EF.Cache.MemoryCacheService<short, CardDTO>(dto => dto.Clone());
        private static int _isFullyLoaded;
        private static readonly object _loadLock = new object();
        private static NosGmContext CreateContext() => DataAccessHelper.CreateContext();
#endif

        #region Methods

        public CardDTO Insert(ref CardDTO card)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    var entity = new Card();
                    CardMapper.ToCard(card, entity);
                    context.Card.Add(entity);
                    context.SaveChanges();
                    if (CardMapper.ToCardDTO(entity, card))
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(card.CardId, card);
                        }
                        return card;
                    }

                    return null;
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        public void Insert(List<CardDTO> cards)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
#if NET11_0_OR_GREATER
                    // One context and one SaveChanges transaction (no nested DAO writes).
                    foreach (var card in cards)
                    {
                        if (card == null) throw new ArgumentException("Null definition in batch.", nameof(cards));
                        var entity = context.Card.Find(card.CardId);
                        if (entity == null)
                        {
                            entity = new Card();
                            CardMapper.ToCard(card, entity);
                            context.Card.Add(entity);
                        }
                        else
                        {
                            CardMapper.ToCard(card, entity);
                        }
                    }
                    context.SaveChanges();
#else
                    context.Configuration.AutoDetectChangesEnabled = false;
                    foreach (var card in cards) InsertOrUpdate(card);
                    context.Configuration.AutoDetectChangesEnabled = true;
                    context.SaveChanges();
#endif
                }

                lock (_loadLock)
                {
                    Volatile.Write(ref _isFullyLoaded, 0);
                    _cache.Clear();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
#if NET11_0_OR_GREATER
                throw;
#endif
            }
        }

        public SaveResult InsertOrUpdate(CardDTO card)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                using (var context = CreateContext())
                {
                    long CardId = card.CardId;
                    var entity = context.Card.FirstOrDefault(c => c.CardId == CardId);

                    if (entity == null)
                    {
                        card = insert(card, context);
                        if (card != null)
                        {
                            lock (_loadLock)
                            {
                                _cache.Set(card.CardId, card);
                            }
                        }
                        return SaveResult.Inserted;
                    }

                    card = update(entity, card, context);
                    if (card != null)
                    {
                        lock (_loadLock)
                        {
                            _cache.Set(card.CardId, card);
                        }
                    }
                    return SaveResult.Updated;
                }
            }
            catch (Exception e)
            {
                Logger.Error(
                    string.Format(Language.Instance.GetMessageFromKey("UPDATE_CARD_ERROR"), card.CardId, e.Message), e);
                return SaveResult.Error;
            }
        }

        public IEnumerable<CardDTO> LoadAll()
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            lock (_loadLock)
            {
                if (Volatile.Read(ref _isFullyLoaded) == 1)
                {
                    return _cache.GetAll().ToList();
                }

                using (var context = CreateContext())
                {
                    var result = new List<CardDTO>();
                    var cacheItems = new List<KeyValuePair<short, CardDTO>>();
                    foreach (var card in context.Card.AsNoTracking())
                    {
                        var dto = new CardDTO();
                        CardMapper.ToCardDTO(card, dto);
                        cacheItems.Add(new KeyValuePair<short, CardDTO>(dto.CardId, dto));
                        result.Add(dto);
                    }

                    _cache.ReplaceAll(cacheItems);
                    Volatile.Write(ref _isFullyLoaded, 1);
                    return result;
                }
            }
        }

        public CacheStatisticsSnapshot GetCacheStatistics()
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            return _cache.GetStatistics();
        }

        public CardDTO LoadById(short cardId)
        {
#if NET11_0_OR_GREATER
            using var operation = _definitions.Enter();
#endif
            try
            {
                if (_cache.TryGetValue(cardId, out var cachedDto))
                {
                    return cachedDto;
                }

                lock (_loadLock)
                {
                    if (_cache.TryGetValue(cardId, out cachedDto))
                    {
                        return cachedDto;
                    }

                    using (var context = CreateContext())
                    {
                        var dto = new CardDTO();
                        if (CardMapper.ToCardDTO(context.Card.AsNoTracking().FirstOrDefault(s => s.CardId.Equals(cardId)), dto))
                        {
                            _cache.Set(cardId, dto);
                            return dto;
                        }

                        return null;
                    }
                }
            }
            catch (Exception e)
            {
                Logger.Error(e);
                return null;
            }
        }

        private static CardDTO insert(CardDTO card, NosGmContext context)
        {
            var entity = new Card();
            CardMapper.ToCard(card, entity);
            context.Card.Add(entity);
            context.SaveChanges();
            if (CardMapper.ToCardDTO(entity, card)) return card;

            return null;
        }

        private static CardDTO update(Card entity, CardDTO card, NosGmContext context)
        {
            if (entity != null)
            {
                CardMapper.ToCard(card, entity);
                context.SaveChanges();
            }

            if (CardMapper.ToCardDTO(entity, card)) return card;

            return null;
        }

        #endregion
    }
}