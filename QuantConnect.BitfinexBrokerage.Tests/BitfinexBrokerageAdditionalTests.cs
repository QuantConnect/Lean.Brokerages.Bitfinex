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
using System.Linq;
using System.Net;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using QuantConnect.Algorithm;
using QuantConnect.Brokerages;
using QuantConnect.Brokerages.Bitfinex;
using QuantConnect.Data;
using QuantConnect.Interfaces;
using QuantConnect.Orders;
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

        [TestCase(OrderType.Limit)]
        [TestCase(OrderType.StopMarket)]
        [TestCase(OrderType.StopLimit)]
        public void DayOrderExpiresAtNextMidnightUtc(OrderType orderType)
        {
            var order = CreateOrder(orderType, new DateTime(2026, 11, 30, 13, 50, 7), TimeInForce.Day);

            Assert.AreEqual("2026-12-01 00:00:00", PlaceOrder(order)["tif"]?.Value<string>());
        }

        [Test]
        public void DayOrderPlacedJustBeforeMidnightExpiresAtThatMidnight()
        {
            var order = CreateOrder(OrderType.Limit, new DateTime(2026, 11, 30, 23, 59, 59), TimeInForce.Day);

            Assert.AreEqual("2026-12-01 00:00:00", PlaceOrder(order)["tif"]?.Value<string>());
        }

        [Test]
        public void DayMarketOrderHasNoTimeInForce()
        {
            var order = CreateOrder(OrderType.Market, new DateTime(2026, 11, 30, 13, 50, 7), TimeInForce.Day);

            Assert.IsNull(PlaceOrder(order)["tif"]);
        }

        [TestCase(OrderType.Market)]
        [TestCase(OrderType.Limit)]
        [TestCase(OrderType.StopMarket)]
        [TestCase(OrderType.StopLimit)]
        public void GoodTilCanceledOrderHasNoTimeInForce(OrderType orderType)
        {
            var order = CreateOrder(orderType, new DateTime(2026, 11, 30, 13, 50, 7), TimeInForce.GoodTilCanceled);

            Assert.IsNull(PlaceOrder(order)["tif"]);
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

        private JObject PlaceOrder(Order order)
        {
            string sent = null;
            _webSocket.Setup(m => m.Send(It.IsAny<string>())).Callback<string>(data => sent = data);

            Assert.IsTrue(_brokerage.PlaceOrder(order));

            var message = JArray.Parse(sent);
            Assert.AreEqual("on", message[1].Value<string>());
            return (JObject)message[3];
        }

        private static Order CreateOrder(OrderType orderType, DateTime time, TimeInForce timeInForce)
        {
            var symbol = Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Bitfinex);
            var properties = new OrderProperties { TimeInForce = timeInForce };
            return orderType switch
            {
                OrderType.Market => new MarketOrder(symbol, 0.01m, time, properties: properties),
                OrderType.Limit => new LimitOrder(symbol, 0.01m, 30000m, time, properties: properties),
                OrderType.StopMarket => new StopMarketOrder(symbol, 0.01m, 70000m, time, properties: properties),
                OrderType.StopLimit => new StopLimitOrder(symbol, 0.01m, 70000m, 70100m, time, properties: properties),
                _ => throw new ArgumentException($"Unexpected order type: {orderType}")
            };
        }
    }
}
