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
using System.Net;
using System.Reflection;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;
using QuantConnect.Algorithm;
using QuantConnect.Brokerages;
using QuantConnect.Brokerages.Bitfinex;
using QuantConnect.Data;
using QuantConnect.Interfaces;
using QuantConnect.Orders;
using QuantConnect.Orders.TimeInForces;
using QuantConnect.Tests.Common.Securities;
using RestSharp;

namespace QuantConnect.Tests.Brokerages.Bitfinex
{
    [TestFixture]
    public class BitfinexBrokerageAdditionalTests
    {
        private BitfinexBrokerage _brokerage;
        private readonly Mock<IWebSocket> _webSocket = new Mock<IWebSocket>();
        private readonly Mock<IRestClient> _restClient = new Mock<IRestClient>();
        private readonly IAlgorithm _algorithm = new QCAlgorithm();

        [SetUp]
        public void Setup()
        {
            var aggregator = new Mock<IDataAggregator>();

            _brokerage = new BitfinexBrokerage(
                _webSocket.Object,
                _restClient.Object,
                "apikey",
                "apisecret",
                _algorithm,
                aggregator.Object,
                null);

            _algorithm.SetBrokerageModel(new BitfinexBrokerageModel());
        }

        [TearDown]
        public void TearDown()
        {
            _brokerage.Disconnect();
            _brokerage.Dispose();
        }

        [Test]
        public void ReturnsCorrectCashBalancesWithMarginPositions()
        {
            _restClient.Setup(m => m.Execute(It.Is<IRestRequest>(r => r.Resource == "/v2/auth/r/wallets")))
                .Returns(new RestResponse
                {
                    Content = @"
[
    [""margin"", ""BTC"", 0, 0, null, null, null],
    [""margin"", ""ETH"", 1, 0, null, null, null],
    [""margin"", ""USD"", 0, 0, null, null, null]
]",
                    StatusCode = HttpStatusCode.OK
                });

            _restClient.Setup(m => m.Execute(It.Is<IRestRequest>(r => r.Resource == "/v2/auth/r/positions")))
                .Returns(new RestResponse
                {
                    Content = @"[[""tBTCUSD"",""ACTIVE"",0.004,9782.71142321,0,0,-2.400852892839999,-5.947343206195589,5114.619993419812,1.0413992183285932,null,143625635,1591796461000,1591796461000,null,0,null,0,0,{""reason"":""TRADE"",""order_id"":46295906640,""liq_stage"":null,""trade_price"":""9782.71142321"",""trade_amount"":""0.004"",""order_id_oppo"":46295895839}]]",
                    StatusCode = HttpStatusCode.OK
                });

            _restClient.Setup(m => m.Execute(It.Is<IRestRequest>(r => r.Resource == "/v2/ticker/tBTCUSD")))
                .Returns(new RestResponse
                {
                    Content = "[9236,21.86775367,9236.1,17.27753753,-76,-0.0082,9236.1,2480.56819599,9339.03025493,9107]",
                    StatusCode = HttpStatusCode.OK
                });

            var balances = _brokerage.GetCashBalance();

            Assert.AreEqual(3, balances.Count);

            var eth = balances.Single(a => a.Currency == "ETH");
            var btc = balances.Single(a => a.Currency == "BTC");
            var usd = balances.Single(a => a.Currency == "USD");

            Assert.AreEqual(1.0, eth.Amount);
            Assert.AreEqual(0.004, btc.Amount);
            // 9236.1 * 0.004
            Assert.AreEqual(-39.13084569284m, usd.Amount);
        }

        [TestCase("1796083200000", 1796083200000L)]
        [TestCase("null", 0L)]
        public void ReadsOrderTimeInForce(string mtsTif, long expected)
        {
            var json = "[1,null,2,\"tBTCUSD\",1796044207000,1796044207000,0.01,0.01,\"EXCHANGE LIMIT\",null," + mtsTif +
                ",null,0,\"ACTIVE\",null,null,30000,0,0,0,null,null,null,0,0,null,null,null,\"API>BFX\",null,null,{}]";

            var order = JsonConvert.DeserializeObject<QuantConnect.Brokerages.Bitfinex.Messages.Order>(json);

            Assert.AreEqual(expected, order.MtsTif);
            Assert.AreEqual("ACTIVE", order.Status);
        }

        [TestCase("2026-12-04 12:00:00", "2026-12-05 00:00:00")]
        [TestCase("2026-12-04 23:59:50", "2026-12-05 00:00:00")]
        [TestCase("2026-12-04 23:59:55", "2026-12-05 00:00:05")]
        public void GetsDayOrderExpireTime(string utcNow, string expected)
        {
            var method = typeof(BitfinexBrokerage).GetMethod("GetDayOrderExpireTime", BindingFlags.NonPublic | BindingFlags.Static);

            var expireTime = method.Invoke(null, new object[] { Parse.DateTimeExact(utcNow, DateFormat.UI) });

            Assert.AreEqual(expected, expireTime);
        }

        [Test]
        public void GetOpenOrdersReadsTimeInForceAndFlags()
        {
            _restClient.Setup(m => m.Execute(It.Is<IRestRequest>(r => r.Resource == "/v2/auth/r/orders")))
                .Returns(new RestResponse
                {
                    Content = "[" +
                        "[1,null,2,\"tBTCUSD\",1796044207000,1796044207000,0.01,0.01,\"LIMIT\",null,1796428800000,null,4160,\"ACTIVE\",null,null,30000,0,0,0,null,null,null,0,0,null,null,null,\"API>BFX\",null,null,{}]," +
                        "[3,null,4,\"tBTCUSD\",1796044207000,1796044207000,0.01,0.01,\"LIMIT\",null,null,null,0,\"ACTIVE\",null,null,30000,0,0,0,null,null,null,0,0,null,null,null,\"API>BFX\",null,null,{}]" +
                        "]",
                    StatusCode = HttpStatusCode.OK
                });

            var orders = _brokerage.GetOpenOrders();

            Assert.AreEqual(2, orders.Count);

            var day = orders.Single(o => o.BrokerId.Contains("1"));
            var dayProperties = (BitfinexOrderProperties)day.Properties;
            Assert.AreEqual(new DateTime(2026, 12, 5), ((GoodTilDateTimeInForce)day.TimeInForce).Expiry);
            Assert.IsTrue(dayProperties.Hidden);
            Assert.IsTrue(dayProperties.PostOnly);

            var goodTilCanceled = orders.Single(o => o.BrokerId.Contains("3"));
            var goodTilCanceledProperties = (BitfinexOrderProperties)goodTilCanceled.Properties;
            Assert.IsInstanceOf<GoodTilCanceledTimeInForce>(goodTilCanceled.TimeInForce);
            Assert.IsFalse(goodTilCanceledProperties.Hidden);
            Assert.IsFalse(goodTilCanceledProperties.PostOnly);
        }

        [Test]
        public void ClearsPartialFillWhenOrderIsCanceled()
        {
            var order = new LimitOrder(Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Bitfinex), 0.02m, 30000m, DateTime.UtcNow);
            typeof(Order).GetProperty(nameof(Order.Id)).SetValue(order, 1);
            order.BrokerId.Add("5");
            _brokerage.CachedOrderIDs.TryAdd(order.Id, order);

            var statuses = new List<OrderStatus>();
            _brokerage.OrdersStatusChanged += (_, orderEvents) => statuses.AddRange(orderEvents.Select(e => e.Status));

            SendMessage("[0,\"tu\",[10,\"tBTCUSD\",1796044207000,5,0.01,30000,\"LIMIT\",30000,1,-0.06,\"USD\"]]");
            SendMessage("[0,\"oc\",[5,null,6,\"tBTCUSD\",1796044207000,1796083200000,0.01,0.02,\"LIMIT\",null,1796083200000,null,0,\"CANCELED\",null,null,30000,0,0,0,null,null,null,0,0,null,null,null,\"API>BFX\",null,null,{}]]");

            Assert.AreEqual(new[] { OrderStatus.PartiallyFilled, OrderStatus.Canceled }, statuses.ToArray());
            Assert.IsEmpty(_brokerage.CachedOrderIDs);

            var fills = (ConcurrentDictionary<int, decimal>)typeof(BitfinexBrokerage)
                .GetField("_fills", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(_brokerage);
            Assert.IsEmpty(fills);
        }

        [Test]
        public void ReportsTradeThatArrivesAfterCancel()
        {
            var order = new LimitOrder(Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Bitfinex), 0.03m, 30000m, DateTime.UtcNow);
            typeof(Order).GetProperty(nameof(Order.Id)).SetValue(order, 1);
            order.BrokerId.Add("5");
            _brokerage.CachedOrderIDs.TryAdd(order.Id, order);

            var orderProcessor = new FakeOrderProcessor();
            orderProcessor.AddOrder(order);
            _algorithm.Transactions.SetOrderProcessor(orderProcessor);

            var events = new List<OrderEvent>();
            _brokerage.OrdersStatusChanged += (_, orderEvents) =>
            {
                // as LEAN does, a partial fill doesn't reopen a canceled order
                if (order.Status != OrderStatus.Canceled)
                {
                    order.Status = orderEvents.Last().Status;
                }
                events.AddRange(orderEvents);
            };

            SendMessage("[0,\"tu\",[10,\"tBTCUSD\",1796044207000,5,0.01,30000,\"LIMIT\",30000,1,-0.06,\"USD\"]]");
            SendMessage("[0,\"oc\",[5,null,6,\"tBTCUSD\",1796044207000,1796083200000,0.01,0.03,\"LIMIT\",null,1796083200000,null,0,\"CANCELED\",null,null,30000,0,0,0,null,null,null,0,0,null,null,null,\"API>BFX\",null,null,{}]]");
            SendMessage("[0,\"tu\",[11,\"tBTCUSD\",1796044208000,5,0.01,30000,\"LIMIT\",30000,1,-0.06,\"USD\"]]");

            Assert.AreEqual(
                new[] { OrderStatus.PartiallyFilled, OrderStatus.Canceled, OrderStatus.PartiallyFilled },
                events.Select(e => e.Status).ToArray());
            Assert.AreEqual(0.01m, events[2].FillQuantity);
            Assert.AreEqual(0.06m, events[2].OrderFee.Value.Amount);
            Assert.AreEqual(OrderStatus.Canceled, order.Status);

            var fills = (ConcurrentDictionary<int, decimal>)typeof(BitfinexBrokerage)
                .GetField("_fills", BindingFlags.NonPublic | BindingFlags.Instance)
                .GetValue(_brokerage);
            Assert.IsEmpty(fills);
        }

        private void SendMessage(string message)
        {
            _webSocket.Raise(m => m.Message += null, _webSocket.Object, new WebSocketMessage(_webSocket.Object, new WebSocketClientWrapper.TextMessage { Message = message }));
        }
    }
}
