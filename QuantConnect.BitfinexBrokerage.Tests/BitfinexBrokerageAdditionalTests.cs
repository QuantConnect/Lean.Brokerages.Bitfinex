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
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using QuantConnect.Algorithm;
using QuantConnect.Brokerages;
using QuantConnect.Brokerages.Bitfinex;
using QuantConnect.Data;
using QuantConnect.Interfaces;
using QuantConnect.Orders;
using QuantConnect.Securities;
using RestSharp;

namespace QuantConnect.Tests.Brokerages.Bitfinex
{
    [TestFixture]
    public class BitfinexBrokerageAdditionalTests
    {
        private BitfinexBrokerage _brokerage;
        private readonly Mock<IWebSocket> _webSocket = new Mock<IWebSocket>();
        private readonly Mock<IRestClient> _restClient = new Mock<IRestClient>();
        private Mock<IOrderProcessor> _orderProcessor;
        private readonly IAlgorithm _algorithm = new QCAlgorithm();
        private static readonly Symbol BtcUsd = Symbol.Create("BTCUSD", SecurityType.Crypto, Market.Bitfinex);

        [SetUp]
        public void Setup()
        {
            var aggregator = new Mock<IDataAggregator>();
            _orderProcessor = new Mock<IOrderProcessor>();
            _algorithm.Transactions.SetOrderProcessor(_orderProcessor.Object);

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

        [Test]
        public void PlaceOrderSendsStopLimitOrderStopAsPriceAndLimitAsPriceAuxLimit()
        {
            var sentMessages = CaptureSentMessages();
            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);

            _brokerage.PlaceOrder(order);

            var parameters = sentMessages.Single()[3];
            Assert.AreEqual("on", sentMessages.Single()[1].Value<string>());
            Assert.AreEqual("STOP LIMIT", parameters["type"].Value<string>());
            Assert.AreEqual("49000", parameters["price"].Value<string>());
            Assert.AreEqual("48500", parameters["price_aux_limit"].Value<string>());
        }

        [Test]
        public void UpdateOrderSendsStopLimitOrderStopAsPriceAndLimitAsPriceAuxLimit()
        {
            var sentMessages = CaptureSentMessages();
            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);
            order.BrokerId.Add("123");
            order.ApplyUpdateOrderRequest(new UpdateOrderRequest(DateTime.UtcNow, order.Id, new UpdateOrderFields { StopPrice = 150m, LimitPrice = 1500m }));

            _brokerage.UpdateOrder(order);

            var parameters = sentMessages.Single()[3];
            Assert.AreEqual("ou", sentMessages.Single()[1].Value<string>());
            Assert.AreEqual(123, parameters["id"].Value<long>());
            Assert.AreEqual("150", parameters["price"].Value<string>());
            Assert.AreEqual("1500", parameters["price_aux_limit"].Value<string>());
        }

        [Test]
        public void GetOpenOrdersReadsStopLimitOrderPriceAsStopAndPriceAuxLimitAsLimit()
        {
            _restClient.Setup(m => m.Execute(It.Is<IRestRequest>(r => r.Resource == "/v2/auth/r/orders")))
                .Returns(new RestResponse
                {
                    Content = @"[[123,null,1,""tBTCUSD"",1591796461000,1591796461000,-0.01,-0.01,""STOP LIMIT"",null,null,null,0,""ACTIVE"",null,null,49000,0,0,48500,null,null,null,0,0,null,null,null,0,0,null,null]]",
                    StatusCode = HttpStatusCode.OK
                });

            var order = (StopLimitOrder)_brokerage.GetOpenOrders().Single();

            Assert.AreEqual(49000m, order.StopPrice);
            Assert.AreEqual(48500m, order.LimitPrice);
        }

        [Test]
        public void UpdateOrderSendsTriggeredStopLimitOrderLimitAsPrice()
        {
            var sentMessages = CaptureSentMessages();
            var orderUpdates = new List<OrderUpdateEvent>();
            _brokerage.OrderUpdated += (_, e) => orderUpdates.Add(e);
            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);
            _brokerage.PlaceOrder(order);
            var clientOrderId = sentMessages.Single()[3]["cid"].Value<long>();

            // Bitfinex accepts the order, then its stop triggers and it becomes a limit order at the limit price
            RaiseMessage($@"[0,""n"",[1591796461000,""on-req"",null,null,{BitfinexOrder(clientOrderId, "EXCHANGE STOP LIMIT", "null", 49000m)},null,""SUCCESS"",""Submitting""]]");
            RaiseMessage($@"[0,""ou"",{BitfinexOrder(clientOrderId, "EXCHANGE LIMIT", @"""EXCHANGE STOP LIMIT""", 48500m)}]");

            Assert.AreEqual(1, orderUpdates.Count);
            Assert.AreEqual(order.Id, orderUpdates[0].OrderId);
            Assert.IsTrue(orderUpdates[0].StopTriggered);

            order.ApplyUpdateOrderRequest(new UpdateOrderRequest(DateTime.UtcNow, order.Id, new UpdateOrderFields { LimitPrice = 48000m }));
            _brokerage.UpdateOrder(order);

            var parameters = sentMessages.Last()[3];
            Assert.AreEqual("ou", sentMessages.Last()[1].Value<string>());
            Assert.AreEqual("48000", parameters["price"].Value<string>());
            Assert.IsNull(parameters["price_aux_limit"]);
        }

        [Test]
        public void UpdateOrderSendsTriggeredRestoredStopLimitOrderLimitAsPrice()
        {
            var sentMessages = CaptureSentMessages();
            var orderUpdates = new List<OrderUpdateEvent>();
            _brokerage.OrderUpdated += (_, e) => orderUpdates.Add(e);
            // an open order restored after a restart, which this brokerage instance never placed
            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);
            order.BrokerId.Add("123");
            _orderProcessor.Setup(m => m.GetOrdersByBrokerageId("123")).Returns(new List<Order> { order });

            RaiseMessage($@"[0,""ou"",{BitfinexOrder(1, "EXCHANGE LIMIT", @"""EXCHANGE STOP LIMIT""", 48500m)}]");

            Assert.AreEqual(1, orderUpdates.Count);
            Assert.AreEqual(order.Id, orderUpdates[0].OrderId);
            Assert.IsTrue(orderUpdates[0].StopTriggered);

            _brokerage.UpdateOrder(order);

            var parameters = sentMessages.Single()[3];
            Assert.AreEqual("ou", sentMessages.Single()[1].Value<string>());
            Assert.AreEqual("48500", parameters["price"].Value<string>());
            Assert.IsNull(parameters["price_aux_limit"]);
        }

        [Test]
        public void UpdateOrderSendsStopLimitOrderTriggeredInOpenOrdersSnapshotLimitAsPrice()
        {
            var sentMessages = CaptureSentMessages();
            var orderUpdates = new List<OrderUpdateEvent>();
            _brokerage.OrderUpdated += (_, e) => orderUpdates.Add(e);
            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);
            order.BrokerId.Add("123");
            _orderProcessor.Setup(m => m.GetOrdersByBrokerageId("123")).Returns(new List<Order> { order });

            // the stop triggered while disconnected: the snapshot on reconnecting holds the order as a limit order
            RaiseMessage($@"[0,""os"",[{BitfinexOrder(1, "EXCHANGE LIMIT", @"""EXCHANGE STOP LIMIT""", 48500m)}]]");

            Assert.AreEqual(1, orderUpdates.Count);
            Assert.AreEqual(order.Id, orderUpdates[0].OrderId);
            Assert.IsTrue(orderUpdates[0].StopTriggered);

            _brokerage.UpdateOrder(order);

            var parameters = sentMessages.Single()[3];
            Assert.AreEqual("48500", parameters["price"].Value<string>());
            Assert.IsNull(parameters["price_aux_limit"]);
        }

        [Test]
        public void UpdateOrderSendsStopLimitOrderTriggeredBeforeItsRegistrationLimitAsPrice()
        {
            var sentMessages = CaptureSentMessages();

            // at startup, the stop triggers after GetOpenOrders read the order and before LEAN registered it
            RaiseMessage($@"[0,""ou"",{BitfinexOrder(1, "EXCHANGE LIMIT", @"""EXCHANGE STOP LIMIT""", 48500m)}]");

            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);
            order.BrokerId.Add("123");
            _brokerage.UpdateOrder(order);

            var parameters = sentMessages.Single()[3];
            Assert.AreEqual("48500", parameters["price"].Value<string>());
            Assert.IsNull(parameters["price_aux_limit"]);
        }

        [Test]
        public void ReportsTriggerOfStopLimitOrderWithItsLeanIdAfterGetOpenOrders()
        {
            var sentMessages = CaptureSentMessages();
            var orderUpdates = new List<OrderUpdateEvent>();
            _brokerage.OrderUpdated += (_, e) => orderUpdates.Add(e);
            var order = new StopLimitOrder(BtcUsd, -0.01m, 49000m, 48500m, DateTime.UtcNow);
            typeof(Order).GetProperty(nameof(Order.Id)).SetValue(order, 42);
            _brokerage.PlaceOrder(order);
            var clientOrderId = sentMessages.Single()[3]["cid"].Value<long>();
            RaiseMessage($@"[0,""n"",[1591796461000,""on-req"",null,null,{BitfinexOrder(clientOrderId, "EXCHANGE STOP LIMIT", "null", 49000m)},null,""SUCCESS"",""Submitting""]]");
            _orderProcessor.Setup(m => m.GetOrdersByBrokerageId("123")).Returns(new List<Order> { order });

            // GetOpenOrders replaces the cached order with the one it read, which has no LEAN id
            _restClient.Setup(m => m.Execute(It.Is<IRestRequest>(r => r.Resource == "/v2/auth/r/orders")))
                .Returns(new RestResponse
                {
                    Content = $"[{BitfinexOrder(clientOrderId, "STOP LIMIT", "null", 49000m)}]",
                    StatusCode = HttpStatusCode.OK
                });
            _brokerage.GetOpenOrders();

            RaiseMessage($@"[0,""ou"",{BitfinexOrder(clientOrderId, "EXCHANGE LIMIT", @"""EXCHANGE STOP LIMIT""", 48500m)}]");

            Assert.AreEqual(1, orderUpdates.Count);
            Assert.AreEqual(42, orderUpdates[0].OrderId);
            Assert.IsTrue(orderUpdates[0].StopTriggered);
        }

        [Test]
        public void DataOnlyInstanceIgnoresOrderUpdates()
        {
            // Bitfinex as data provider only has no algorithm
            using var brokerage = new BitfinexBrokerage(_webSocket.Object, _restClient.Object, "apikey", "apisecret", null, new Mock<IDataAggregator>().Object, null);

            Assert.DoesNotThrow(() => RaiseMessage($@"[0,""ou"",{BitfinexOrder(1, "EXCHANGE LIMIT", "null", 48500m)}]"));
        }

        private static string BitfinexOrder(long clientOrderId, string type, string typePrevJson, decimal price)
        {
            return $@"[123,null,{clientOrderId},""tBTCUSD"",1591796461000,1591796461000,-0.01,-0.01,""{type}"",{typePrevJson},null,null,0,""ACTIVE"",null,null,{price.ToStringInvariant()},0,0,48500,null,null,null,0,0,null,null,null,0,0,null,null]";
        }

        private void RaiseMessage(string message)
        {
            _webSocket.Raise(m => m.Message += null, _webSocket.Object,
                new WebSocketMessage(_webSocket.Object, new WebSocketClientWrapper.TextMessage { Message = message }));
        }

        private List<JArray> CaptureSentMessages()
        {
            var sentMessages = new List<JArray>();
            _webSocket.Setup(m => m.Send(It.IsAny<string>())).Callback<string>(message => sentMessages.Add(JArray.Parse(message)));
            return sentMessages;
        }
    }
}
