package com.function;

import com.microsoft.azure.functions.annotation.*;
import com.microsoft.azure.functions.*;
import java.util.*;

/**
 * Azure Functions with Event Hub trigger.
 */
public class TemplateClassName {
    /**
     * This function will be invoked when an event is received from Event Hub.
     */
    @FunctionName("TemplateFunctionName")
    public void run(
        @EventHubTrigger(name = "message", eventHubName = "EventHubNameValue", connection = "ConnectionValue", consumerGroup = "ConsumerGroupValue", cardinality = Cardinality.MANY) List<String> message,
        final ExecutionContext context
    ) {
        context.getLogger().info("Java Event Hub trigger function executed.");
        context.getLogger().info("Length:" + message.size());
        message.forEach(singleMessage -> context.getLogger().info(singleMessage));
    }
}
