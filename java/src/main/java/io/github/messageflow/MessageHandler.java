package io.github.messageflow;

import java.lang.annotation.Documented;
import java.lang.annotation.ElementType;
import java.lang.annotation.Retention;
import java.lang.annotation.RetentionPolicy;
import java.lang.annotation.Target;

/** Declares a {@link Handler} class so that {@link HandlerRegistry} can discover it. */
@Documented
@Retention(RetentionPolicy.RUNTIME)
@Target(ElementType.TYPE)
public @interface MessageHandler {

    /**
     * The chain the handler belongs to.
     *
     * @return the name of the chain
     */
    String chain() default "default";

    /**
     * The position of the handler; lower values run first.
     *
     * @return the position of the handler
     */
    int order() default 0;

    /**
     * The unique name of the handler; the name of its class when empty.
     *
     * @return the name of the handler
     */
    String name() default "";
}
