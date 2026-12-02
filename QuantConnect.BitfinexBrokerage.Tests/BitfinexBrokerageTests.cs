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
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Reflection;
using Newtonsoft.Json;
using RestSharp;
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

        [Test]
        public void DayLimitOrderExpiresAtNextMidnightUtc()
        {
            var parameters = new LimitOrderTestParameters(StaticSymbol, 1000m, 100m, new OrderProperties { TimeInForce = TimeInForce.Day });
            var order = PlaceOrderWaitForStatus(parameters.CreateLongOrder(GetDefaultQuantity()), OrderStatus.Submitted);
            try
            {
                var bitfinexOrder = GetBitfinexOpenOrders().Single(o => order.BrokerId.Contains(o.Id.ToStringInvariant()));

                var expectedExpiry = order.Time.Date.AddDays(1);
                Assert.AreEqual(expectedExpiry, Time.UnixMillisecondTimeStampToDateTime(bitfinexOrder.MtsTif));
            }
            finally
            {
                Assert.IsTrue(Brokerage.CancelOrder(order));
            }
        }

        /// <summary>
        /// Gets the open orders as Bitfinex reports them, including the fields LEAN orders don't keep
        /// </summary>
        private QuantConnect.Brokerages.Bitfinex.Messages.Order[] GetBitfinexOpenOrders()
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var type = typeof(BitfinexBrokerage);

            var endpoint = (string)type.GetMethod("GetEndpoint", flags).Invoke(Brokerage, ["auth/r/orders"]);
            var request = new RestRequest(endpoint, Method.POST);
            request.AddJsonBody("{}");
            type.GetMethod("SignRequest", flags).Invoke(Brokerage, [request, endpoint, new Dictionary<string, object>()]);
            var response = (IRestResponse)type.GetMethod("ExecuteRestRequest", flags).Invoke(Brokerage, [request]);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, response.Content);

            return JsonConvert.DeserializeObject<QuantConnect.Brokerages.Bitfinex.Messages.Order[]>(response.Content);
        }

        [Test]
        public override void GetAccountHoldings()
        {
            Assert.IsEmpty(Brokerage.GetAccountHoldings());
        }
    }
}
