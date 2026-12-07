/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
*/

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using QuantConnect.Interfaces;
using QuantConnect.Securities;
using NUnit.Framework;
using QuantConnect.Brokerages.Bitfinex;
using QuantConnect.Configuration;
using Moq;
using QuantConnect.Brokerages;
using QuantConnect.Tests.Common.Securities;
using QuantConnect.Lean.Engine.DataFeeds;
using QuantConnect.Orders;

namespace QuantConnect.Tests.Brokerages.Bitfinex
{
    [TestFixture]
    public partial class BitfinexBrokerageTests : BrokerageTests
    {
        /// <summary>
        /// Creates the brokerage under test and connects it
        /// </summary>
        /// <param name="orderProvider"></param>
        /// <param name="securityProvider"></param>
        /// <returns></returns>
        protected override IBrokerage CreateBrokerage(IOrderProvider orderProvider, ISecurityProvider securityProvider)
        {
            var security = securityProvider.GetSecurity(Symbol);
            var securities = new SecurityManager(new TimeKeeper(DateTime.UtcNow, TimeZones.NewYork))
            {
                {Symbol, security}
            };

            var transactions = new SecurityTransactionManager(null, securities);
            transactions.SetOrderProcessor(new FakeOrderProcessor());
            var algorithmSettings = new AlgorithmSettings();

            var algorithm = new Mock<IAlgorithm>();
            algorithm.Setup(a => a.Transactions).Returns(transactions);
            algorithm.Setup(a => a.BrokerageModel).Returns(new BitfinexBrokerageModel(AccountType.Cash));
            algorithm.Setup(a => a.Portfolio).Returns(new SecurityPortfolioManager(securities, transactions, algorithmSettings));
            algorithm.Setup(a => a.Securities).Returns(securities);

            return new BitfinexBrokerage(
                    Config.Get("bitfinex-api-key"),
                    Config.Get("bitfinex-api-secret"),
                    algorithm.Object,
                    new AggregationManager(),
                    null
                );
        }

        /// <summary>
        /// Gets the symbol to be traded, must be shortable
        /// </summary>
        protected override Symbol Symbol => StaticSymbol;
        private static Symbol StaticSymbol => Symbol.Create("TESTBTCTESTUSD", SecurityType.Crypto, Market.Bitfinex);

        /// <summary>
        /// Gets the security type associated with the <see cref="BrokerageTests.Symbol" />
        /// </summary>
        protected override SecurityType SecurityType => SecurityType.Crypto;

        private static TestCaseData[] OrderParameters =>
        [
            new TestCaseData(new MarketOrderTestParameters(StaticSymbol)),
            new TestCaseData(new LimitOrderTestParameters(StaticSymbol, 1000m, 100m)),
            new TestCaseData(new StopMarketOrderTestParameters(StaticSymbol, 1000m, 100m)),
            new TestCaseData(new StopLimitOrderTestParameters(StaticSymbol, 1000m, 100m)),
        ];

        /// <summary>
        /// Gets the current market price of the specified security
        /// </summary>
        protected override decimal GetAskPrice(Symbol symbol)
        {
            var tick = ((BitfinexBrokerage)Brokerage).GetTick(symbol);
            return tick.AskPrice;
        }

        /// <summary>
        /// Returns whether or not the brokers order methods implementation are async
        /// </summary>
        protected override bool IsAsync() => true;

        /// <summary>
        /// Returns whether or not the brokers order cancel method implementation is async
        /// </summary>
        protected override bool IsCancelAsync() => true;

        /// <summary>
        /// Gets the default order quantity
        /// </summary>
        protected override decimal GetDefaultQuantity() => 0.04m;

        [TestCaseSource(nameof(OrderParameters))]
        public override void CancelOrders(OrderTestParameters parameters)
        {
            base.CancelOrders(parameters);
        }

        [TestCaseSource(nameof(OrderParameters))]
        public override void LongFromZero(OrderTestParameters parameters)
        {
            base.LongFromZero(parameters);

            if (parameters is not MarketOrderTestParameters)
            {
                // We expect the orders to be open
                var openOrders = Brokerage.GetOpenOrders();
                Assert.AreEqual(1, openOrders.Count);

                var expectedOrderType = parameters switch
                {
                    LimitOrderTestParameters _ => typeof(LimitOrder),
                    StopMarketOrderTestParameters _ => typeof(StopMarketOrder),
                    StopLimitOrderTestParameters _ => typeof(StopLimitOrder),
                    _ => throw new ArgumentException("Unsupported order type for this test", nameof(parameters))
                };

                // Check that the order type matches the expected type
                Assert.IsInstanceOf(expectedOrderType, openOrders[0]);
            }
        }

        [TestCaseSource(nameof(OrderParameters))]
        public override void CloseFromLong(OrderTestParameters parameters)
        {
            base.CloseFromLong(parameters);
        }

        [TestCaseSource(nameof(OrderParameters))]
        public override void ShortFromZero(OrderTestParameters parameters)
        {
            base.ShortFromZero(parameters);
        }

        [TestCaseSource(nameof(OrderParameters))]
        public override void CloseFromShort(OrderTestParameters parameters)
        {
            base.CloseFromShort(parameters);
        }

        [TestCaseSource(nameof(OrderParameters))]
        public override void ShortFromLong(OrderTestParameters parameters)
        {
            base.ShortFromLong(parameters);
        }

        [TestCaseSource(nameof(OrderParameters))]
        public override void LongFromShort(OrderTestParameters parameters)
        {
            base.LongFromShort(parameters);
        }

        protected override void ModifyOrderUntilFilled(Order order, OrderTestParameters parameters, double secondsTimeout = 90)
        {
            if (order is not StopLimitOrder stopLimitOrder)
            {
                base.ModifyOrderUntilFilled(order, parameters, secondsTimeout);
                return;
            }

            // Lean's helper moves the limit to the ask, where a sell rests unfilled on the test pair:
            // move the stop past the market so it triggers, and the limit across the spread so it then fills
            ModifyOrdersUntilFilled([order], () =>
            {
                var askPrice = GetAskPrice(order.Symbol);
                var isBuy = order.Direction == OrderDirection.Buy;
                if (isBuy
                    ? stopLimitOrder.StopPrice <= askPrice && stopLimitOrder.LimitPrice >= askPrice
                    : stopLimitOrder.StopPrice >= askPrice && stopLimitOrder.LimitPrice <= askPrice)
                {
                    return false;
                }
                order.ApplyUpdateOrderRequest(new UpdateOrderRequest(DateTime.UtcNow, order.Id, new UpdateOrderFields
                {
                    StopPrice = Math.Round(askPrice * (isBuy ? 0.9m : 1.1m)),
                    LimitPrice = Math.Round(askPrice * (isBuy ? 1.1m : 0.9m))
                }));
                return true;
            }, secondsTimeout);
        }

        [TestCase(OrderDirection.Buy)]
        [TestCase(OrderDirection.Sell)]
        public void StopLimitOrderTriggersAtStopPriceAndFillsWithinLimitPrice(OrderDirection direction)
        {
            // the market has already crossed the stop, so the order triggers, and the limit is across the spread, so it then fills
            var askPrice = GetAskPrice(Symbol);
            var isBuy = direction == OrderDirection.Buy;
            var stopPrice = Math.Round(askPrice * (isBuy ? 0.9m : 1.1m));
            var limitPrice = Math.Round(askPrice * (isBuy ? 1.1m : 0.9m));
            var quantity = isBuy ? GetDefaultQuantity() : -GetDefaultQuantity();
            var order = new StopLimitOrder(Symbol, quantity, stopPrice, limitPrice, DateTime.UtcNow);

            var fillPrices = new ConcurrentQueue<decimal>();
            EventHandler<List<OrderEvent>> onOrdersStatusChanged = (_, orderEvents) =>
            {
                foreach (var orderEvent in orderEvents.Where(e => e.OrderId == order.Id && e.FillQuantity != 0))
                {
                    fillPrices.Enqueue(orderEvent.FillPrice);
                }
            };
            Brokerage.OrdersStatusChanged += onOrdersStatusChanged;

            try
            {
                // Bitfinex triggers stops on the pair's trades, which the test pair has about once a minute
                PlaceOrderWaitForStatus(order, OrderStatus.Filled, secondsTimeout: 180);
            }
            finally
            {
                Brokerage.OrdersStatusChanged -= onOrdersStatusChanged;
            }

            Assert.IsNotEmpty(fillPrices);
            foreach (var fillPrice in fillPrices)
            {
                if (isBuy)
                {
                    Assert.LessOrEqual(fillPrice, limitPrice);
                }
                else
                {
                    Assert.GreaterOrEqual(fillPrice, limitPrice);
                }
            }
        }

        [Test]
        public void UpdateTriggeredStopLimitOrderMovesItsLimit()
        {
            // a buy stop below the market triggers, and a limit far below the market keeps the order open after that
            var askPrice = GetAskPrice(Symbol);
            var order = new StopLimitOrder(Symbol, GetDefaultQuantity(), Math.Round(askPrice * 0.9m), Math.Round(askPrice * 0.5m), DateTime.UtcNow);

            using var stopTriggeredEvent = new ManualResetEvent(false);
            using var filledEvent = new ManualResetEvent(false);
            EventHandler<OrderUpdateEvent> onOrderUpdated = (_, e) =>
            {
                if (e.OrderId == order.Id && e.StopTriggered)
                {
                    stopTriggeredEvent.Set();
                }
            };
            EventHandler<List<OrderEvent>> onOrdersStatusChanged = (_, orderEvents) =>
            {
                if (orderEvents.Any(e => e.OrderId == order.Id && e.Status == OrderStatus.Filled))
                {
                    filledEvent.Set();
                }
            };
            Brokerage.OrderUpdated += onOrderUpdated;
            Brokerage.OrdersStatusChanged += onOrdersStatusChanged;

            try
            {
                PlaceOrderWaitForStatus(order, OrderStatus.Submitted);
                // Bitfinex triggers stops on the pair's trades, which the test pair has about once a minute
                Assert.IsTrue(stopTriggeredEvent.WaitOne(TimeSpan.FromSeconds(180)), "The stop wasn't triggered");

                // the order is now a limit order on Bitfinex: a limit across the spread fills it
                order.ApplyUpdateOrderRequest(new UpdateOrderRequest(DateTime.UtcNow, order.Id, new UpdateOrderFields { LimitPrice = Math.Round(askPrice * 1.1m) }));
                Assert.IsTrue(Brokerage.UpdateOrder(order));
                Assert.IsTrue(filledEvent.WaitOne(TimeSpan.FromSeconds(30)), "The order wasn't filled");
            }
            finally
            {
                Brokerage.OrderUpdated -= onOrderUpdated;
                Brokerage.OrdersStatusChanged -= onOrdersStatusChanged;
            }
        }

        [Test]
        public void UpdateSentAsUntriggeredAfterTheTriggerDoesNotMoveTheLimitToTheStop()
        {
            // a buy stop below the market triggers, and a limit far below the market keeps the order open after that
            var askPrice = GetAskPrice(Symbol);
            var limitPrice = Math.Round(askPrice * 0.5m);
            var order = new StopLimitOrder(Symbol, GetDefaultQuantity(), Math.Round(askPrice * 0.9m), limitPrice, DateTime.UtcNow);

            using var stopTriggeredEvent = new ManualResetEvent(false);
            using var updateAnsweredEvent = new ManualResetEvent(false);
            EventHandler<OrderUpdateEvent> onOrderUpdated = (_, e) =>
            {
                if (e.OrderId == order.Id && e.StopTriggered)
                {
                    stopTriggeredEvent.Set();
                }
            };
            EventHandler<List<OrderEvent>> onOrdersStatusChanged = (_, orderEvents) =>
            {
                if (orderEvents.Any(e => e.OrderId == order.Id && e.Status == OrderStatus.UpdateSubmitted))
                {
                    updateAnsweredEvent.Set();
                }
            };
            EventHandler<BrokerageMessageEvent> onMessage = (_, e) =>
            {
                if (e.Type == BrokerageMessageType.Warning)
                {
                    updateAnsweredEvent.Set();
                }
            };
            Brokerage.OrderUpdated += onOrderUpdated;
            Brokerage.OrdersStatusChanged += onOrdersStatusChanged;
            Brokerage.Message += onMessage;

            try
            {
                PlaceOrderWaitForStatus(order, OrderStatus.Submitted);
                // Bitfinex triggers stops on the pair's trades, which the test pair has about once a minute
                Assert.IsTrue(stopTriggeredEvent.WaitOne(TimeSpan.FromSeconds(180)), "The stop wasn't triggered");

                // an update that reaches Bitfinex after the trigger, sent before the brokerage learnt of it: stop as price, limit as price_aux_limit
                var triggeredStopLimitOrders = (ConcurrentDictionary<string, bool>)typeof(BitfinexBrokerage)
                    .GetField("_triggeredStopLimitOrders", BindingFlags.NonPublic | BindingFlags.Instance)
                    .GetValue(Brokerage);
                triggeredStopLimitOrders.Clear();
                Assert.IsTrue(Brokerage.UpdateOrder(order));
                Assert.IsTrue(updateAnsweredEvent.WaitOne(TimeSpan.FromSeconds(10)), "Bitfinex didn't answer the update");
            }
            finally
            {
                Brokerage.OrderUpdated -= onOrderUpdated;
                Brokerage.OrdersStatusChanged -= onOrdersStatusChanged;
                Brokerage.Message -= onMessage;
            }

            var openOrder = (LimitOrder)Brokerage.GetOpenOrders().Single(o => o.BrokerId.Contains(order.BrokerId.Single()));
            Assert.AreEqual(limitPrice, openOrder.LimitPrice, "Bitfinex moved the triggered order's limit to its stop");
        }

        [Test]
        public void GetOpenOrdersWhenStopLimitOrderIsUpdated()
        {
            // a sell stop far below the market, so it doesn't trigger before or after the update
            var parameters = new StopLimitOrderTestParameters(StaticSymbol, 1000m, 100m);
            var order = (StopLimitOrder)PlaceOrderWaitForStatus(parameters.CreateShortOrder(GetDefaultQuantity()), OrderStatus.Submitted);

            using var updateSubmittedEvent = new ManualResetEvent(false);
            EventHandler<List<OrderEvent>> onOrdersStatusChanged = (_, orderEvents) =>
            {
                if (orderEvents.Any(e => e.OrderId == order.Id && e.Status == OrderStatus.UpdateSubmitted))
                {
                    updateSubmittedEvent.Set();
                }
            };
            Brokerage.OrdersStatusChanged += onOrdersStatusChanged;

            try
            {
                order.ApplyUpdateOrderRequest(new UpdateOrderRequest(DateTime.UtcNow, order.Id, new UpdateOrderFields { StopPrice = 150m, LimitPrice = 1500m }));
                Assert.IsTrue(Brokerage.UpdateOrder(order));
                Assert.IsTrue(updateSubmittedEvent.WaitOne(TimeSpan.FromSeconds(10)), "The order wasn't updated");
            }
            finally
            {
                Brokerage.OrdersStatusChanged -= onOrdersStatusChanged;
            }

            var openOrder = (StopLimitOrder)Brokerage.GetOpenOrders().Single(o => o.BrokerId.Contains(order.BrokerId.Single()));

            Assert.AreEqual(150m, openOrder.StopPrice);
            Assert.AreEqual(1500m, openOrder.LimitPrice);
        }

        [Test]
        public override void GetAccountHoldings()
        {
            Assert.IsEmpty(Brokerage.GetAccountHoldings());
        }
    }
}
